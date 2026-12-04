package com.streamhub.app.ui.components

import androidx.compose.foundation.background
import androidx.compose.foundation.basicMarquee
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Star
import androidx.compose.material3.Icon
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import coil.compose.AsyncImage
import com.streamhub.app.data.models.MediaItem
import com.streamhub.app.data.models.isFullyCompleted
import com.streamhub.app.ui.theme.AccentGold
import com.streamhub.app.ui.theme.CardBorderDark
import com.streamhub.app.ui.theme.PrimaryRed
import com.streamhub.app.ui.theme.SurfaceDark
import com.streamhub.app.ui.theme.TextPrimary
import com.streamhub.app.ui.theme.TextSecondary
import com.streamhub.app.ui.theme.bouncyClickable
import com.streamhub.app.ui.theme.bouncyCombinedClickable
import androidx.compose.ui.platform.LocalHapticFeedback
import androidx.compose.ui.hapticfeedback.HapticFeedbackType

import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.compositionLocalOf
import androidx.compose.foundation.layout.fillMaxHeight
import com.streamhub.app.data.WatchHistoryManager
import com.streamhub.app.ui.theme.AccentOrange
import com.streamhub.app.data.HomeScreenLayoutManager
import com.streamhub.app.data.PosterLayout
import kotlinx.coroutines.delay

/**
 * CompositionLocal indicating whether a parent scroll container (vertical or horizontal)
 * is currently scrolling or flinging. Marquees pause during scrolling to guarantee 120 FPS.
 */
val LocalIsScrollInProgress = compositionLocalOf { false }

@Composable
fun MediaCard(
    item: MediaItem,
    onClick: () -> Unit,
    onLongClick: (() -> Unit)? = null,
    modifier: Modifier = Modifier,
    isScrolling: Boolean = LocalIsScrollInProgress.current
) {
    val layoutConfig by HomeScreenLayoutManager.layoutConfig.collectAsState()
    val isLandscape = layoutConfig.posterLayout == PosterLayout.LANDSCAPE
    val cardAspectRatio = if (isLandscape) 1.777f else 0.7f
    val imageUrl = if (isLandscape && item.bannerUrl.isNotBlank()) item.bannerUrl else item.posterUrl
    val defaultCardWidth = if (isLandscape) layoutConfig.posterSize.landscapeWidthDp.dp else layoutConfig.posterSize.cardWidthDp.dp
    val effectiveModifier = if (modifier == Modifier) Modifier.width(defaultCardWidth) else modifier

    var canMarquee by remember { mutableStateOf(false) }

    LaunchedEffect(isScrolling) {
        if (isScrolling) {
            canMarquee = false
        } else {
            // Settle pause: wait 900ms after scroll halts before initiating auto-scroll
            delay(900L)
            canMarquee = true
        }
    }
    val isMovie = item.category.equals("MOVIE", ignoreCase = true) || 
                  item.category.equals("Movies", ignoreCase = true) || 
                  item.type.equals("MOVIE", ignoreCase = true) ||
                  item.relationType.contains("Movie", ignoreCase = true)

    val effectiveSeason = com.streamhub.app.data.FranchiseManager.getEffectiveSeasonNumber(item)
    val effectivePart = com.streamhub.app.data.FranchiseManager.getEffectivePartNumber(item)
    val movieSeq = if (isMovie) (effectiveSeason.takeIf { it > 0 }) else null
    val seasonBadgeText = com.streamhub.app.data.FranchiseManager.getPosterBadge(item) ?: (if (isMovie) "MOVIE" else "S$effectiveSeason")
    val seasonSubtitleText = com.streamhub.app.data.FranchiseManager.getSeasonCardSubtitle(item, includeDuration = false)

    val watchHistory by WatchHistoryManager.historyFlow.collectAsState()
    val progress = watchHistory[item.id]
    val isCompleted = progress?.isFullyCompleted(item.episodes.size) == true
    val isWatchingInProgress = progress != null && progress.positionMs > 5000L && progress.durationMs > 0L && !isCompleted
    val progressFraction = if (isWatchingInProgress) {
        (progress!!.positionMs.toFloat() / progress.durationMs.toFloat()).coerceIn(0.04f, 1f)
    } else 0f

    val haptic = LocalHapticFeedback.current

    Column(
        modifier = effectiveModifier
            .bouncyCombinedClickable(
                onLongClick = if (onLongClick != null) {
                    {
                        haptic.performHapticFeedback(HapticFeedbackType.LongPress)
                        onLongClick()
                    }
                } else null,
                onClick = onClick
            )
    ) {
        Box(
            modifier = Modifier
                .fillMaxWidth()
                .aspectRatio(cardAspectRatio)
                .clip(RoundedCornerShape(12.dp))
                .background(SurfaceDark)
                .border(1.dp, CardBorderDark, RoundedCornerShape(12.dp))
        ) {
            AsyncImage(
                model = imageUrl,
                contentDescription = item.title,
                contentScale = ContentScale.Crop,
                placeholder = androidx.compose.ui.graphics.painter.ColorPainter(Color(0xFF2A2A2A)),
                error = androidx.compose.ui.graphics.painter.ColorPainter(Color(0xFF2A2A2A)),
                fallback = androidx.compose.ui.graphics.painter.ColorPainter(Color(0xFF2A2A2A)),
                modifier = Modifier.fillMaxSize()
            )

            // Gradient Overlay
            Box(
                modifier = Modifier
                    .fillMaxSize()
                    .background(
                        Brush.verticalGradient(
                            colors = listOf(Color.Transparent, Color(0x990A0A0F), Color(0xEE0A0A0F))
                        )
                    )
            )

            // Season / Relation / Movie Sequence Badge Top Left (Single Source of Truth: FranchiseManager)
            val posterBadge = com.streamhub.app.data.FranchiseManager.getPosterBadge(item)
            val topLeftBadge = posterBadge?.takeIf { !isMovie || it != "MOVIE" }?.let { badge ->
                val color = when {
                    badge in setOf("OVA", "ONA", "SPECIAL") -> Color(0xCCF59E0B)
                    badge == "SIDE" || badge == "EXTRA" -> Color(0xCC0284C7)
                    isMovie -> Color(0xCCFF5722)
                    else -> Color(0xCC7C4DFF)
                }
                Pair(badge, color)
            }

            if (topLeftBadge != null) {
                Box(
                    modifier = Modifier
                        .align(Alignment.TopStart)
                        .padding(6.dp)
                        .clip(RoundedCornerShape(4.dp))
                        .background(topLeftBadge.second)
                        .padding(horizontal = 5.dp, vertical = 2.dp)
                ) {
                    Text(
                        text = topLeftBadge.first,
                        color = Color.White,
                        fontSize = 9.sp,
                        fontWeight = FontWeight.Black
                    )
                }
            }

            // Rating Bottom Left
            if (item.rating.isNotBlank()) {
                Row(
                    modifier = Modifier
                        .align(Alignment.BottomStart)
                        .padding(8.dp),
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Icon(
                        imageVector = Icons.Default.Star,
                        contentDescription = "Rating",
                        tint = AccentGold,
                        modifier = Modifier.height(12.dp)
                    )
                    Spacer(modifier = Modifier.width(3.dp))
                    Text(
                        text = item.rating,
                        color = TextPrimary,
                        fontSize = 11.sp,
                        fontWeight = FontWeight.Bold
                    )
                }
            }

            // Netflix-Style Resume Progress Bar along bottom edge
            if (isWatchingInProgress) {
                Box(
                    modifier = Modifier
                        .align(Alignment.BottomCenter)
                        .fillMaxWidth()
                        .height(3.5.dp)
                        .background(Color(0x99000000))
                ) {
                    Box(
                        modifier = Modifier
                            .fillMaxHeight()
                            .fillMaxWidth(progressFraction)
                            .background(PrimaryRed)
                    )
                }
            } else if (isCompleted) {
                Box(
                    modifier = Modifier
                        .align(Alignment.BottomCenter)
                        .fillMaxWidth()
                        .height(3.dp)
                        .background(Color(0xFF4CAF50))
                )
            }
        }

        Spacer(modifier = Modifier.height(6.dp))

        val titleModifier = if (canMarquee) {
            Modifier
                .fillMaxWidth()
                .basicMarquee(
                    iterations = Int.MAX_VALUE,
                    initialDelayMillis = 1000,
                    repeatDelayMillis = 2500,
                    velocity = 30.dp
                )
        } else {
            Modifier.fillMaxWidth()
        }

        Text(
            text = item.title,
            color = TextPrimary,
            fontSize = 13.sp,
            fontWeight = FontWeight.SemiBold,
            maxLines = 1,
            overflow = TextOverflow.Ellipsis,
            modifier = titleModifier
        )

        val metaSubtitle = if (isWatchingInProgress) {
            val p = progress!!
            val remainingMs = (p.durationMs - p.positionMs).coerceAtLeast(0L)
            val remainingMin = (remainingMs / 60000).toInt()
            val remainingText = if (remainingMin > 0) "${remainingMin}m left" else "<1m left"
            if (!isMovie) {
                val epNum = if (item.episodes.isNotEmpty()) {
                    item.episodes.getOrNull(progress.episodeNumber)?.episodeNumber ?: (progress.episodeNumber + 1)
                } else (progress.episodeNumber + 1)
                "Ep $epNum • $remainingText"
            } else {
                remainingText
            }
        } else {
            if (!isMovie && (effectiveSeason >= 1 || (effectivePart != null && effectivePart > 0))) {
                // FranchiseManager already formats "Season X • Year • N Episodes" without duplicating year
                seasonSubtitleText.ifBlank { item.category.ifBlank { "Series" } }
            } else {
                val parts = mutableListOf<String>()
                if (isMovie) {
                    if (movieSeq != null && movieSeq > 1) {
                        parts.add("Movie $movieSeq")
                    } else {
                        parts.add("Movie")
                    }
                    if (item.releaseYear.isNotBlank()) {
                        parts.add(item.releaseYear)
                    }
                } else {
                    if (item.relationType.contains("OVA", ignoreCase = true)) {
                        parts.add("OVA")
                    } else if (item.relationType.contains("Special", ignoreCase = true)) {
                        parts.add("Special")
                    } else if (item.relationType.contains("Side Story", ignoreCase = true)) {
                        parts.add("Side Story")
                    } else if (item.category.isNotBlank() && !item.category.equals("ANIME", ignoreCase = true)) {
                        parts.add(item.category)
                    }
                    if (item.releaseYear.isNotBlank()) {
                        parts.add(item.releaseYear)
                    }
                    val epLabel = item.totalEpisodes.trim().takeIf { it.isNotEmpty() }?.let { epText ->
                        if (epText.endsWith("Eps", ignoreCase = true) || epText.endsWith("Episodes", ignoreCase = true)) epText else "$epText Episodes"
                    } ?: if (item.episodes.isNotEmpty()) "${item.episodes.size} Episodes" else null
                    if (epLabel != null) {
                        parts.add(epLabel)
                    }
                }

                if (parts.isEmpty()) {
                    item.category.ifBlank { "Media" }
                } else {
                    parts.joinToString(" • ")
                }
            }
        }

        val subtitleModifier = if (canMarquee) {
            Modifier
                .fillMaxWidth()
                .basicMarquee(
                    iterations = Int.MAX_VALUE,
                    initialDelayMillis = 1800,
                    repeatDelayMillis = 2500,
                    velocity = 26.dp
                )
        } else {
            Modifier.fillMaxWidth()
        }

        Text(
            text = metaSubtitle,
            color = if (isWatchingInProgress) AccentOrange else TextSecondary,
            fontSize = 11.sp,
            fontWeight = if (isWatchingInProgress) FontWeight.Bold else FontWeight.Normal,
            maxLines = 1,
            overflow = TextOverflow.Ellipsis,
            modifier = subtitleModifier
        )
    }
}

