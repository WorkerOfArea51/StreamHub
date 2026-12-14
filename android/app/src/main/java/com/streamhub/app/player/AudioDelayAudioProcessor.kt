package com.streamhub.app.player

import androidx.annotation.OptIn
import androidx.media3.common.C
import androidx.media3.common.audio.AudioProcessor
import androidx.media3.common.audio.BaseAudioProcessor
import androidx.media3.common.util.UnstableApi
import java.nio.ByteBuffer
import kotlin.math.min

/**
 * Low-overhead PCM delay processor for Android ExoPlayer audio sync (-5000..+5000ms).
 * - Zero-allocation and pass-through when delayMs == 0 and internal buffer is empty.
 * - Positive delay inserts encoding-accurate silence and buffers PCM in a lazy ring buffer sized to need.
 * - Negative delay drops initial frames once per flush/offset reduction so audio shifts earlier relative to video.
 * - Drains all buffered frames on [onQueueEndOfStream] so end-of-file audio is never truncated.
 */
@OptIn(UnstableApi::class)
class AudioDelayAudioProcessor : BaseAudioProcessor() {

    @Volatile
    private var targetDelayMs: Long = 0L

    private var ringBuffer: ByteArray = ByteArray(0)
    private var ringHead: Int = 0
    private var ringCount: Int = 0
    private var silenceRemainingBytes: Int = 0
    private var skipRemainingBytes: Int = 0
    private var lastAppliedDelayMs: Long = 0L

    fun setDelayMs(delayMs: Long) {
        val clamped = delayMs.coerceIn(-5000L, 5000L)
        if (clamped < 0L && clamped != lastAppliedDelayMs && inputAudioFormat.sampleRate > 0 && inputAudioFormat.bytesPerFrame > 0) {
            val deltaNegMs = if (lastAppliedDelayMs < 0L) (lastAppliedDelayMs - clamped).coerceAtLeast(0L) else -clamped
            skipRemainingBytes += (((deltaNegMs * inputAudioFormat.sampleRate) / 1000L).toInt() * inputAudioFormat.bytesPerFrame)
        } else if (clamped >= 0L) {
            skipRemainingBytes = 0
        }
        lastAppliedDelayMs = clamped
        targetDelayMs = clamped
    }

    override fun onConfigure(inputAudioFormat: AudioProcessor.AudioFormat): AudioProcessor.AudioFormat {
        val valid = inputAudioFormat.encoding == C.ENCODING_PCM_8BIT ||
            inputAudioFormat.encoding == C.ENCODING_PCM_16BIT ||
            inputAudioFormat.encoding == C.ENCODING_PCM_24BIT ||
            inputAudioFormat.encoding == C.ENCODING_PCM_32BIT ||
            inputAudioFormat.encoding == C.ENCODING_PCM_FLOAT
        if (!valid || inputAudioFormat.bytesPerFrame <= 0 || inputAudioFormat.sampleRate <= 0) {
            throw AudioProcessor.UnhandledAudioFormatException(inputAudioFormat)
        }
        return inputAudioFormat
    }

    override fun queueInput(inputBuffer: ByteBuffer) {
        val frameBytes = inputAudioFormat.bytesPerFrame.coerceAtLeast(1)
        if (skipRemainingBytes > 0 && inputBuffer.hasRemaining()) {
            val skipAligned = (min(skipRemainingBytes, inputBuffer.remaining()) / frameBytes) * frameBytes
            if (skipAligned > 0) {
                inputBuffer.position(inputBuffer.position() + skipAligned)
                skipRemainingBytes -= skipAligned
            }
        }

        val remaining = inputBuffer.remaining()
        if (remaining <= 0) return

        val desiredMs = targetDelayMs
        if (desiredMs <= 0L && ringCount == 0 && silenceRemainingBytes == 0) {
            val out = replaceOutputBuffer(remaining)
            out.put(inputBuffer)
            out.flip()
            return
        }

        val alignedRemaining = (remaining / frameBytes) * frameBytes
        if (alignedRemaining <= 0) return

        val maxAllowedBytes = ((5000L * inputAudioFormat.sampleRate) / 1000L).toInt() * frameBytes
        val desiredBytes = if (desiredMs > 0L) {
            (((desiredMs * inputAudioFormat.sampleRate) / 1000L).toInt() * frameBytes).coerceIn(0, maxAllowedBytes)
        } else 0

        if (desiredBytes > ringBuffer.size) {
            // Lazy growth capped to actual requested delay (+ small headroom) instead of eager 30 MB allocation
            val nextCap = min(maxAllowedBytes, desiredBytes + frameBytes * 1024)
            val newBuf = ByteArray(nextCap)
            copyRingTo(newBuf)
            ringBuffer = newBuf
            ringHead = 0
        }

        val currentQueued = ringCount + silenceRemainingBytes
        if (desiredBytes > currentQueued) {
            silenceRemainingBytes += (desiredBytes - currentQueued)
        } else if (desiredBytes < currentQueued) {
            var excess = currentQueued - desiredBytes
            val dropSil = min(excess, silenceRemainingBytes)
            silenceRemainingBytes -= dropSil
            excess -= dropSil
            if (excess > 0 && ringCount > 0) {
                val dropRing = min(excess, ringCount)
                ringHead = (ringHead + dropRing) % ringBuffer.size
                ringCount -= dropRing
            }
        }

        val out = replaceOutputBuffer(alignedRemaining)
        var needOut = alignedRemaining
        val silenceByte: Byte = if (inputAudioFormat.encoding == C.ENCODING_PCM_8BIT) 0x80.toByte() else 0

        if (silenceRemainingBytes > 0) {
            val emitSil = min(needOut, silenceRemainingBytes)
            for (i in 0 until emitSil) out.put(silenceByte)
            silenceRemainingBytes -= emitSil
            needOut -= emitSil
        }

        if (needOut > 0 && ringCount > 0) {
            val emitRing = min(needOut, ringCount)
            popRingInto(out, emitRing)
            needOut -= emitRing
        }

        if (needOut > 0) {
            val oldLimit = inputBuffer.limit()
            inputBuffer.limit(inputBuffer.position() + needOut)
            out.put(inputBuffer)
            inputBuffer.limit(oldLimit)
        }

        val toPush = inputBuffer.remaining()
        if (toPush > 0 && ringBuffer.isNotEmpty()) {
            val space = ringBuffer.size - ringCount
            if (toPush > space) {
                val overflow = toPush - space
                ringHead = (ringHead + overflow) % ringBuffer.size
                ringCount -= overflow
            }
            pushRingFrom(inputBuffer, min(toPush, ringBuffer.size))
        } else if (inputBuffer.hasRemaining()) {
            inputBuffer.position(inputBuffer.limit())
        }

        out.flip()
    }

    override fun onQueueEndOfStream() {
        val totalRemaining = silenceRemainingBytes + ringCount
        if (totalRemaining <= 0) return
        val out = replaceOutputBuffer(totalRemaining)
        val silenceByte: Byte = if (inputAudioFormat.encoding == C.ENCODING_PCM_8BIT) 0x80.toByte() else 0
        if (silenceRemainingBytes > 0) {
            for (i in 0 until silenceRemainingBytes) out.put(silenceByte)
            silenceRemainingBytes = 0
        }
        if (ringCount > 0) {
            popRingInto(out, ringCount)
        }
        out.flip()
    }

    override fun onFlush() {
        ringHead = 0
        ringCount = 0
        silenceRemainingBytes = 0
        val desiredMs = targetDelayMs
        skipRemainingBytes = if (desiredMs < 0L && inputAudioFormat.sampleRate > 0 && inputAudioFormat.bytesPerFrame > 0) {
            (((-desiredMs * inputAudioFormat.sampleRate) / 1000L).toInt() * inputAudioFormat.bytesPerFrame)
        } else 0
    }

    override fun onReset() {
        ringHead = 0
        ringCount = 0
        silenceRemainingBytes = 0
        skipRemainingBytes = 0
        lastAppliedDelayMs = 0L
        ringBuffer = ByteArray(0)
    }

    private fun copyRingTo(dest: ByteArray) {
        if (ringCount <= 0 || ringBuffer.isEmpty()) return
        val firstPart = min(ringCount, ringBuffer.size - ringHead)
        System.arraycopy(ringBuffer, ringHead, dest, 0, firstPart)
        val secondPart = ringCount - firstPart
        if (secondPart > 0) {
            System.arraycopy(ringBuffer, 0, dest, firstPart, secondPart)
        }
    }

    private fun popRingInto(dest: ByteBuffer, count: Int) {
        if (count <= 0 || ringBuffer.isEmpty()) return
        val firstPart = min(count, ringBuffer.size - ringHead)
        dest.put(ringBuffer, ringHead, firstPart)
        val secondPart = count - firstPart
        if (secondPart > 0) {
            dest.put(ringBuffer, 0, secondPart)
        }
        ringHead = (ringHead + count) % ringBuffer.size
        ringCount -= count
    }

    private fun pushRingFrom(src: ByteBuffer, count: Int) {
        if (count <= 0 || ringBuffer.isEmpty()) return
        val tail = (ringHead + ringCount) % ringBuffer.size
        val firstPart = min(count, ringBuffer.size - tail)
        src.get(ringBuffer, tail, firstPart)
        val secondPart = count - firstPart
        if (secondPart > 0) {
            src.get(ringBuffer, 0, secondPart)
        }
        ringCount += count
    }
}
