package com.streamhub.app.player

import androidx.annotation.OptIn
import androidx.media3.common.C
import androidx.media3.common.Format
import androidx.media3.common.PlaybackException
import androidx.media3.common.util.UnstableApi
import androidx.media3.datasource.HttpDataSource
import java.io.IOException
import java.net.SocketTimeoutException
import java.net.UnknownHostException
import java.util.Locale

private val KNOWN_TRACK_LANGUAGES = listOf(
    "english" to "English",
    "hindi" to "Hindi",
    "japanese" to "Japanese",
    "spanish" to "Spanish",
    "french" to "French",
    "german" to "German",
    "korean" to "Korean",
    "chinese" to "Chinese",
    "mandarin" to "Chinese",
    "cantonese" to "Cantonese",
    "tamil" to "Tamil",
    "telugu" to "Telugu",
    "malayalam" to "Malayalam",
    "kannada" to "Kannada",
    "bengali" to "Bengali",
    "marathi" to "Marathi",
    "punjabi" to "Punjabi",
    "gujarati" to "Gujarati",
    "russian" to "Russian",
    "italian" to "Italian",
    "portuguese" to "Portuguese",
    "arabic" to "Arabic",
    "turkish" to "Turkish",
    "vietnamese" to "Vietnamese",
    "thai" to "Thai",
    "indonesian" to "Indonesian",
    "polish" to "Polish",
    "dutch" to "Dutch",
    "swedish" to "Swedish",
    "norwegian" to "Norwegian",
    "danish" to "Danish",
    "finnish" to "Finnish",
    "greek" to "Greek",
    "hebrew" to "Hebrew",
    "ukrainian" to "Ukrainian",
    "czech" to "Czech",
    "hungarian" to "Hungarian",
    "romanian" to "Romanian",
    "persian" to "Persian",
    "farsi" to "Persian",
    "filipino" to "Filipino",
    "tagalog" to "Filipino",
    "urdu" to "Urdu"
)

internal fun cleanTrackName(label: String?, language: String?, isSubtitle: Boolean = false): String {
    var langDisplay = if (!language.isNullOrBlank() && language != "und") {
        try {
            val loc = Locale(language)
            val name = loc.displayLanguage
            if (name.isNotBlank() && !name.equals(language, ignoreCase = true)) {
                name.replaceFirstChar { if (it.isLowerCase()) it.titlecase(Locale.ROOT) else it.toString() }
            } else ""
        } catch (_: Exception) { "" }
    } else ""

    if (langDisplay.isBlank() && !label.isNullOrBlank()) {
        val lower = label.lowercase(Locale.ROOT)
        val matched = KNOWN_TRACK_LANGUAGES.firstOrNull { (pattern, _) ->
            lower.contains(Regex("""\b$pattern\b""", RegexOption.IGNORE_CASE))
        }
        if (matched != null) {
            langDisplay = matched.second
        }
    }
    return langDisplay
}

@OptIn(UnstableApi::class)
internal fun findHttpStatus(error: Throwable): Int {
    var current: Throwable? = error
    var depth = 0
    while (current != null && depth < 6) {
        if (current is HttpDataSource.InvalidResponseCodeException) {
            return current.responseCode
        }
        current = current.cause
        depth++
    }
    return 0
}

@OptIn(UnstableApi::class)
internal fun classifyPlayerError(error: Throwable): PlayerErrorInfo {
    val message = error.localizedMessage ?: error.message ?: "Unknown playback error"
    val httpStatus = findHttpStatus(error)

    return when (error) {
        is PlaybackException -> {
            when {
                httpStatus in 500..599 -> PlayerErrorInfo(
                    PlayerErrorType.STREAM_RESOLVE,
                    "Streaming server is offline or restarting (HTTP $httpStatus). Try again shortly.",
                    canRetry = true,
                    httpStatusCode = httpStatus
                )
                httpStatus == 404 || httpStatus == 410 -> PlayerErrorInfo(
                    PlayerErrorType.SOURCE_NOT_FOUND,
                    "This video link has expired or was removed (HTTP $httpStatus). Refresh the episode links.",
                    canRetry = true,
                    httpStatusCode = httpStatus
                )
                httpStatus == 401 || httpStatus == 403 -> PlayerErrorInfo(
                    PlayerErrorType.STREAM_RESOLVE,
                    "Session expired or access denied (HTTP $httpStatus). Please re-enter your access code from Profile.",
                    canRetry = false,
                    httpStatusCode = httpStatus
                )
                httpStatus == 429 -> PlayerErrorInfo(
                    PlayerErrorType.STREAM_RESOLVE,
                    "Too many requests right now (HTTP 429). Wait a moment and try again.",
                    canRetry = true,
                    httpStatusCode = httpStatus
                )
                else -> when (error.errorCode) {
                    PlaybackException.ERROR_CODE_IO_NETWORK_CONNECTION_FAILED,
                    PlaybackException.ERROR_CODE_IO_NETWORK_CONNECTION_TIMEOUT,
                    PlaybackException.ERROR_CODE_IO_INVALID_HTTP_CONTENT_TYPE,
                    PlaybackException.ERROR_CODE_IO_BAD_HTTP_STATUS -> {
                        PlayerErrorInfo(PlayerErrorType.NETWORK, message, canRetry = true, httpStatusCode = httpStatus)
                    }
                    PlaybackException.ERROR_CODE_DECODER_INIT_FAILED,
                    PlaybackException.ERROR_CODE_DECODING_FAILED,
                    PlaybackException.ERROR_CODE_DECODER_QUERY_FAILED -> {
                        PlayerErrorInfo(PlayerErrorType.DECODER, "This video format isn't supported by your device's decoder.", canRetry = false)
                    }
                    PlaybackException.ERROR_CODE_IO_FILE_NOT_FOUND,
                    PlaybackException.ERROR_CODE_IO_NO_PERMISSION -> {
                        PlayerErrorInfo(PlayerErrorType.SOURCE_NOT_FOUND, "This video source is currently unreachable or unavailable.", canRetry = true, httpStatusCode = httpStatus)
                    }
                    else -> PlayerErrorInfo(PlayerErrorType.UNKNOWN, message, canRetry = true, httpStatusCode = httpStatus)
                }
            }
        }
        is IOException,
        is SocketTimeoutException,
        is UnknownHostException -> {
            PlayerErrorInfo(PlayerErrorType.NETWORK, "Network connection failed. Check your internet and retry.", canRetry = true, httpStatusCode = httpStatus)
        }
        else -> PlayerErrorInfo(PlayerErrorType.UNKNOWN, message, canRetry = true, httpStatusCode = httpStatus)
    }
}

@OptIn(UnstableApi::class)
internal fun buildSubtitleTrackLabel(format: Format, fallbackIndex: Int): String {
    if (!format.label.isNullOrBlank() && format.label!!.startsWith("[Ext]")) {
        return format.label!!
    }
    val lang = cleanTrackName(format.label, format.language)
    val isSdh = (format.label?.contains("sdh", ignoreCase = true) == true) ||
        (format.roleFlags and C.ROLE_FLAG_DESCRIBES_MUSIC_AND_SOUND != 0)
    val isForced = (format.selectionFlags and C.SELECTION_FLAG_FORCED != 0) ||
        (format.label?.contains("forced", ignoreCase = true) == true)
    val isDefault = (format.selectionFlags and C.SELECTION_FLAG_DEFAULT != 0)

    val mime = format.sampleMimeType?.lowercase(Locale.ROOT) ?: ""
    val codecs = format.codecs?.lowercase(Locale.ROOT) ?: ""
    val labelLower = format.label?.lowercase(Locale.ROOT) ?: ""
    val isAss = mime.contains("ssa") || mime.contains("ass") || codecs.contains("ass") || codecs.contains("ssa") || labelLower.contains(".ass") || labelLower.contains("ass")
    val isPgs = mime.contains("pgs") || mime.contains("hdmv") || mime.contains("dvb") || mime.contains("vobsub") || labelLower.contains("pgs")
    val isVtt = mime.contains("vtt") || mime.contains("webvtt") || labelLower.contains(".vtt") || labelLower.contains("vtt")
    val isSrt = mime.contains("subrip") || mime.contains("x-subrip") || labelLower.contains(".srt") || labelLower.contains("srt")
    val isTtml = mime.contains("ttml") || mime.contains("xml")

    val codecBadge = when {
        isAss -> "[ASS]"
        isPgs -> "[PGS]"
        isSrt -> "[SRT]"
        isVtt -> "[VTT]"
        isTtml -> "[TTML]"
        else -> null
    }

    val defaultBadge = if (isDefault) "(Default)" else if (isForced) "(Forced)" else null
    val sdhBadge = if (isSdh && !isForced) "[SDH]" else null

    val baseName = lang.ifEmpty { "Subtitle $fallbackIndex" }
    return listOfNotNull(baseName, defaultBadge, sdhBadge, codecBadge).joinToString(" ")
}

@OptIn(UnstableApi::class)
internal fun buildAudioTrackLabel(format: Format, fallbackIndex: Int): String {
    val lang = cleanTrackName(format.label, format.language)
    val mime = format.sampleMimeType?.lowercase(Locale.ROOT)
    val codecs = format.codecs?.lowercase(Locale.ROOT) ?: ""
    val labelLower = format.label?.lowercase(Locale.ROOT) ?: ""
    val codec = when {
        mime?.contains("eac3") == true || mime?.contains("e-ac-3") == true || codecs.contains("eac3") || codecs.contains("ec-3") || labelLower.contains("e-ac-3") || labelLower.contains("eac3") || labelLower.contains("ddp") || labelLower.contains("dd+") -> "E-AC3"
        mime?.contains("ac-3") == true || mime?.contains("ac3") == true || codecs.contains("ac-3") || codecs.contains("ac3") || labelLower.contains("ac-3") || labelLower.contains("ac3") || labelLower.contains("dd5.1") || labelLower.contains("dd 5.1") -> "AC3"
        mime?.contains("true-hd") == true || mime?.contains("truehd") == true || codecs.contains("truehd") || codecs.contains("mlp") || labelLower.contains("truehd") -> "Dolby TrueHD"
        mime?.contains("dts-hd") == true || codecs.contains("dts-hd") || labelLower.contains("dts-hd") || labelLower.contains("dtshd") -> "DTS-HD"
        mime?.contains("dts") == true || codecs.contains("dts") || labelLower.contains("dts") -> "DTS"
        mime?.contains("opus") == true || codecs.contains("opus") || labelLower.contains("opus") -> "Opus"
        mime?.contains("flac") == true || codecs.contains("flac") || labelLower.contains("flac") -> "FLAC"
        mime?.contains("vorbis") == true || codecs.contains("vorbis") || labelLower.contains("vorbis") -> "Vorbis"
        mime?.contains("mp4a-latm") == true || mime?.contains("aac") == true || codecs.contains("mp4a") || codecs.contains("aac") || labelLower.contains("aac") -> "AAC"
        mime?.contains("mpeg") == true || mime?.contains("mp3") == true || labelLower.contains("mp3") -> "MP3"
        else -> null
    }
    val isDefault = format.selectionFlags and C.SELECTION_FLAG_DEFAULT != 0
    val isForced = format.selectionFlags and C.SELECTION_FLAG_FORCED != 0
    val defaultSuffix = if (isDefault) " (Default)" else if (isForced) " (Forced)" else ""
    val codecSuffix = if (codec != null) " [$codec]" else ""
    val baseName = lang.ifEmpty { "Audio ${fallbackIndex + 1}" }
    return "$baseName$defaultSuffix$codecSuffix"
}
