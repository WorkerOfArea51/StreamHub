package com.streamhub.app.ui.components

import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.core.FastOutSlowInEasing
import androidx.compose.animation.core.LinearEasing
import androidx.compose.animation.core.LinearOutSlowInEasing
import androidx.compose.animation.core.RepeatMode
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.Spring
import androidx.compose.animation.core.animateDpAsState
import androidx.compose.animation.core.animateFloat
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.infiniteRepeatable
import androidx.compose.animation.core.rememberInfiniteTransition
import androidx.compose.animation.core.spring
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.scaleIn
import androidx.compose.animation.scaleOut
import androidx.compose.animation.slideInVertically
import androidx.compose.animation.slideOutVertically
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.interaction.collectIsPressedAsState
import androidx.compose.ui.hapticfeedback.HapticFeedbackType
import androidx.compose.ui.platform.LocalHapticFeedback
import androidx.compose.runtime.rememberCoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.wrapContentWidth
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.Sort
import androidx.compose.material.icons.filled.Add
import androidx.compose.material.icons.filled.AdminPanelSettings
import androidx.compose.material.icons.filled.ArrowDropDown
import androidx.compose.material.icons.filled.AutoStories
import androidx.compose.material.icons.filled.Build
import androidx.compose.material.icons.filled.Check
import androidx.compose.material.icons.filled.Close
import androidx.compose.material.icons.filled.Download
import androidx.compose.material.icons.filled.HourglassTop
import androidx.compose.material.icons.filled.Layers
import androidx.compose.material.icons.filled.Movie
import androidx.compose.material.icons.filled.PlayArrow
import androidx.compose.material.icons.filled.Shuffle
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.animation.animateColorAsState
import androidx.compose.foundation.layout.offset
import androidx.compose.ui.draw.shadow
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.drawscope.DrawScope
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.streamhub.app.ui.navigation.Screen
import com.streamhub.app.ui.theme.AccentGold
import com.streamhub.app.ui.theme.AccentOrange
import com.streamhub.app.ui.theme.CardBorderDark
import com.streamhub.app.ui.theme.PrimaryRed
import com.streamhub.app.ui.theme.SurfaceDark
import com.streamhub.app.ui.theme.TextPrimary
import com.streamhub.app.ui.theme.TextSecondary
import com.streamhub.app.ui.theme.bouncyClickable
import com.streamhub.app.ui.theme.bouncyTouch
import kotlin.math.PI
import kotlin.math.cos
import kotlin.math.sin

/**
 * Material 3 Expressive UI Suite:
 * - ExpressiveLoadingIndicator: Organic multi-petal shape-morphing rotating spinner.
 * - ExpressiveFloatingNavBar: Floating capsule dock bottom navigation with glassmorphism and spring physics.
 * - ExpressiveHoldPopup: Floating hold tooltip pill with spring physics.
 * - ExpressiveDualSelectorSplitButton: Connected season & arc selector split button.
 * - ExpressiveStudioButton: Owner speed-dial FAB menu for Creator Studio & Studio Tools.
 */

// =========================================================================
// 2. Material 3 Expressive Morphing Loading Indicator
// =========================================================================

/**
 * Google Material 3 Expressive organic multi-petal shape-morphing rotating spinner.
 * Replaces boring indeterminate circles with a fluid living shape that pulses and rotates.
 */
@Composable
fun ExpressiveLoadingIndicator(
    modifier: Modifier = Modifier,
    color: Color = MaterialTheme.colorScheme.primary,
    accentColor: Color = AccentOrange,
    size: Dp = 36.dp
) {
    val infiniteTransition = rememberInfiniteTransition(label = "m3_expressive_loader")

    // Continuous 360 rotation
    val rotation by infiniteTransition.animateFloat(
        initialValue = 0f,
        targetValue = 360f,
        animationSpec = infiniteRepeatable(
            animation = tween(2200, easing = LinearEasing),
            repeatMode = RepeatMode.Restart
        ),
        label = "rotation"
    )

    // Morph oscillation (cycles shape lobes from flower to star)
    val morphPhase by infiniteTransition.animateFloat(
        initialValue = 0f,
        targetValue = (2 * PI).toFloat(),
        animationSpec = infiniteRepeatable(
            animation = tween(1800, easing = LinearEasing),
            repeatMode = RepeatMode.Restart
        ),
        label = "morphPhase"
    )

    // Breathing pulse scale
    val pulseScale by infiniteTransition.animateFloat(
        initialValue = 0.88f,
        targetValue = 1.08f,
        animationSpec = infiniteRepeatable(
            animation = tween(900, easing = FastOutSlowInEasing),
            repeatMode = RepeatMode.Reverse
        ),
        label = "pulseScale"
    )

    Canvas(
        modifier = modifier
            .size(size)
            .graphicsLayer {
                rotationZ = rotation
                scaleX = pulseScale
                scaleY = pulseScale
            }
    ) {
        val centerX = this.size.width / 2f
        val centerY = this.size.height / 2f
        val baseRadius = (this.size.minDimension / 2f) * 0.72f
        val lobeCount = 6 // 6-petal organic morphing flower

        val path = Path()
        val steps = 90
        for (i in 0 until steps) {
            val angle = (i.toFloat() / steps) * (2 * PI).toFloat()
            // Harmonic wave for petal morphology: r(theta) = R * (1 + A * sin(k*theta + phase))
            val wave = 0.24f * sin(lobeCount * angle + morphPhase)
            val r = baseRadius * (1f + wave)
            val x = centerX + r * cos(angle)
            val y = centerY + r * sin(angle)

            if (i == 0) {
                path.moveTo(x, y)
            } else {
                path.lineTo(x, y)
            }
        }
        path.close()

        // Outer morphing gradient ribbon
        drawPath(
            path = path,
            brush = Brush.sweepGradient(
                listOf(color, accentColor, color)
            ),
            style = Stroke(width = 3.dp.toPx(), cap = StrokeCap.Round)
        )

        // Center pulsating organic core
        drawCircle(
            color = color.copy(alpha = 0.35f),
            radius = baseRadius * 0.35f
        )
        drawCircle(
            color = Color.White.copy(alpha = 0.85f),
            radius = baseRadius * 0.16f
        )
    }
}

// =========================================================================
// 3. Material 3 Expressive Floating Capsule Dock Navigation Bar
// =========================================================================

/**
 * Material 3 Expressive Floating Chips Navigation Bar:
 * - ZERO Matte Dock Surface: The heavy enclosing background container is completely removed,
 *   allowing content and media cards to float freely behind individual chips.
 * - Individual Floating Island Chips (50dp × 46dp, RoundedCornerShape(16.dp)) with subtle dark surface,
 *   subtle border, and elevation.
 * - Fluid Viscosity Liquid Indicator: Dynamically wired to HomeScreenLayoutManager.layoutConfig.fluidViscosity
 *   (Water Flow, Honey / Viscous, Snappy M3E). Uses dual-spring harmonic oscillation (lead/tail springs)
 *   to create authentic liquid droplet stretching and snapping between tabs, 100% cohesive with the top nav bar!
 * - Interactive Press & Hold Feedback: Long-pressing any chip pops up the M3 Expressive Hold Pill with haptic feedback.
 */
@Composable
fun ExpressiveFloatingNavBar(
    screens: List<Screen>,
    currentRoute: String?,
    onScreenSelected: (Screen) -> Unit,
    modifier: Modifier = Modifier
) {
    val haptic = LocalHapticFeedback.current
    val coroutineScope = rememberCoroutineScope()
    var activeHoldLabel by remember { mutableStateOf<String?>(null) }
    var activeHoldIcon by remember { mutableStateOf<ImageVector?>(null) }
    var dismissJob by remember { mutableStateOf<Job?>(null) }

    fun triggerHold(screen: Screen) {
        haptic.performHapticFeedback(HapticFeedbackType.LongPress)
        activeHoldLabel = screen.title
        activeHoldIcon = screen.icon
        dismissJob?.cancel()
        dismissJob = coroutineScope.launch {
            delay(1800)
            activeHoldLabel = null
            activeHoldIcon = null
        }
    }

    // Connect to User-Configured Fluid Viscosity from Settings
    val homeLayoutConfig by com.streamhub.app.data.HomeScreenLayoutManager.layoutConfig.collectAsState()
    val fluidViscosity = homeLayoutConfig.fluidViscosity

    val selectedIndex = remember(currentRoute, screens) {
        screens.indexOfFirst { it.route == currentRoute }.coerceAtLeast(0)
    }
    var previousIndex by remember { mutableIntStateOf(selectedIndex) }
    val movingRight = selectedIndex >= previousIndex
    LaunchedEffect(selectedIndex) {
        previousIndex = selectedIndex
    }

    val singleChipWidth = 50.dp
    val chipHeight = 46.dp
    val chipGap = 6.dp
    val chipShape = RoundedCornerShape(16.dp)

    val stepDistance = singleChipWidth + chipGap
    val targetStart = stepDistance * selectedIndex
    val targetEnd = targetStart + singleChipWidth

    // Dual Spring physics based on selected FluidViscosity setting (Matching Top Nav Bar 1:1)
    val leadSpring = spring<Dp>(
        dampingRatio = fluidViscosity.dampingRatio,
        stiffness = fluidViscosity.leadStiffness
    )
    val tailSpring = spring<Dp>(
        dampingRatio = fluidViscosity.dampingRatio,
        stiffness = fluidViscosity.tailStiffness
    )

    val startSpring = if (movingRight) tailSpring else leadSpring
    val endSpring = if (movingRight) leadSpring else tailSpring

    val animatedStart by animateDpAsState(
        targetValue = targetStart,
        animationSpec = startSpring,
        label = "navFluidStart"
    )
    val animatedEnd by animateDpAsState(
        targetValue = targetEnd,
        animationSpec = endSpring,
        label = "navFluidEnd"
    )

    val fluidIndicatorWidth = (animatedEnd - animatedStart).coerceAtLeast(singleChipWidth)

    Box(
        modifier = modifier
            .fillMaxWidth()
            .navigationBarsPadding()
            .padding(horizontal = 16.dp, vertical = 8.dp),
        contentAlignment = Alignment.BottomCenter
    ) {
        Column(
            horizontalAlignment = Alignment.CenterHorizontally
        ) {
            // M3 Expressive Hold Popup Pill
            AnimatedVisibility(
                visible = activeHoldLabel != null,
                enter = fadeIn(spring(dampingRatio = Spring.DampingRatioMediumBouncy)) +
                        slideInVertically(spring(dampingRatio = Spring.DampingRatioMediumBouncy)) { it } +
                        scaleIn(initialScale = 0.82f),
                exit = fadeOut(tween(140)) +
                        slideOutVertically { it / 2 } +
                        scaleOut(targetScale = 0.88f)
            ) {
                Surface(
                    shape = CircleShape,
                    color = MaterialTheme.colorScheme.surfaceContainerHighest,
                    shadowElevation = 8.dp,
                    tonalElevation = 6.dp,
                    modifier = Modifier.padding(bottom = 10.dp)
                ) {
                    Row(
                        verticalAlignment = Alignment.CenterVertically,
                        modifier = Modifier.padding(horizontal = 16.dp, vertical = 8.dp)
                    ) {
                        activeHoldIcon?.let { icon ->
                            Icon(
                                imageVector = icon,
                                contentDescription = null,
                                tint = MaterialTheme.colorScheme.primary,
                                modifier = Modifier.size(17.dp)
                            )
                            Spacer(modifier = Modifier.width(7.dp))
                        }
                        Text(
                            text = activeHoldLabel.orEmpty(),
                            color = MaterialTheme.colorScheme.onSurface,
                            fontWeight = FontWeight.Bold,
                            fontSize = 13.sp
                        )
                    }
                }
            }

            // Floating Chips Cluster Container (ZERO Matte Dock Surface)
            val totalClusterWidth = (singleChipWidth * screens.size) + (chipGap * (screens.size - 1))

            Box(
                modifier = Modifier
                    .width(totalClusterWidth)
                    .height(chipHeight)
                    .pointerInput(screens) {
                        detectTapGestures(
                            onTap = { offset ->
                                val stepPx = size.width / screens.size.toFloat()
                                val tappedIndex = (offset.x / stepPx).toInt().coerceIn(0, screens.lastIndex)
                                activeHoldLabel = null
                                onScreenSelected(screens[tappedIndex])
                            }
                        )
                    },
                contentAlignment = Alignment.CenterStart
            ) {
                // Layer 1: Background Floating Island Chips (Subtle Dark Surface & Elevation)
                Row(
                    modifier = Modifier.fillMaxSize(),
                    horizontalArrangement = Arrangement.spacedBy(chipGap),
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    screens.forEach { _ ->
                        Box(
                            modifier = Modifier
                                .size(width = singleChipWidth, height = chipHeight)
                                .shadow(elevation = 8.dp, shape = chipShape, ambientColor = Color.Black, spotColor = Color.Black)
                                .clip(chipShape)
                                .background(Color(0xFF171722))
                                .border(
                                    width = 1.dp,
                                    color = Color.White.copy(alpha = 0.15f),
                                    shape = chipShape
                                )
                        )
                    }
                }

                // Layer 2: Fluid Viscosity Liquid Indicator (Surges & Stretches Across Chips!)
                Box(
                    modifier = Modifier
                        .offset(x = animatedStart)
                        .size(width = fluidIndicatorWidth, height = chipHeight)
                        .shadow(
                            elevation = 10.dp,
                            shape = chipShape,
                            spotColor = MaterialTheme.colorScheme.primary.copy(alpha = 0.6f)
                        )
                        .clip(chipShape)
                        .background(MaterialTheme.colorScheme.primary)
                )

                // Layer 3: Foreground Interactive Icon Chips with Touch Spring & Long-Press
                Row(
                    modifier = Modifier.fillMaxSize(),
                    horizontalArrangement = Arrangement.spacedBy(chipGap),
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    screens.forEachIndexed { _, screen ->
                        val isSelected = currentRoute == screen.route
                        ExpressiveNavFloatingChipItem(
                            screen = screen,
                            isSelected = isSelected,
                            chipWidth = singleChipWidth,
                            chipHeight = chipHeight,
                            shape = chipShape,
                            onClick = {
                                activeHoldLabel = null
                                onScreenSelected(screen)
                            },
                            onHold = {
                                triggerHold(screen)
                            }
                        )
                    }
                }
            }
        }
    }
}

@OptIn(ExperimentalFoundationApi::class)
@Composable
private fun ExpressiveNavFloatingChipItem(
    screen: Screen,
    isSelected: Boolean,
    chipWidth: Dp,
    chipHeight: Dp,
    shape: androidx.compose.ui.graphics.Shape,
    onClick: () -> Unit,
    onHold: () -> Unit
) {
    val interactionSource = remember { MutableInteractionSource() }
    val isPressed by interactionSource.collectIsPressedAsState()

    val scale by animateFloatAsState(
        targetValue = if (isPressed) 0.88f else 1.0f,
        animationSpec = spring(
            dampingRatio = Spring.DampingRatioMediumBouncy,
            stiffness = Spring.StiffnessMediumLow
        ),
        label = "nav_item_scale"
    )

    val contentColor by animateColorAsState(
        targetValue = if (isSelected) MaterialTheme.colorScheme.onPrimary else Color(0xFFE2E2E8),
        animationSpec = tween(180),
        label = "nav_item_color"
    )

    Box(
        modifier = Modifier
            .size(width = chipWidth, height = chipHeight)
            .graphicsLayer {
                scaleX = scale
                scaleY = scale
            }
            .clip(shape)
            .combinedClickable(
                interactionSource = interactionSource,
                indication = null,
                onClick = onClick,
                onLongClick = onHold
            ),
        contentAlignment = Alignment.Center
    ) {
        screen.icon?.let { iconVec ->
            Icon(
                imageVector = iconVec,
                contentDescription = screen.title,
                tint = contentColor,
                modifier = Modifier.size(22.dp)
            )
        }
    }
}

// =========================================================================
// Expressive Category Icon Chip & Reusable Hold Popup
// =========================================================================

/**
 * Reusable M3 Expressive Floating Hold Popup Pill.
 * Pops up with bouncy spring physics when any icon button is held.
 */
@Composable
fun ExpressiveHoldPopup(
    visible: Boolean,
    label: String?,
    icon: ImageVector? = null,
    accentColor: Color = MaterialTheme.colorScheme.primary,
    modifier: Modifier = Modifier
) {
    AnimatedVisibility(
        visible = visible && !label.isNullOrBlank(),
        enter = fadeIn(spring(dampingRatio = Spring.DampingRatioMediumBouncy)) +
                slideInVertically(spring(dampingRatio = Spring.DampingRatioMediumBouncy)) { -it / 2 } +
                scaleIn(initialScale = 0.82f),
        exit = fadeOut(tween(140)) +
                slideOutVertically { -it / 2 } +
                scaleOut(targetScale = 0.88f),
        modifier = modifier
    ) {
        Surface(
            shape = CircleShape,
            color = MaterialTheme.colorScheme.surfaceContainerHighest,
            shadowElevation = 8.dp,
            tonalElevation = 6.dp
        ) {
            Row(
                verticalAlignment = Alignment.CenterVertically,
                modifier = Modifier.padding(horizontal = 16.dp, vertical = 8.dp)
            ) {
                if (icon != null) {
                    Icon(
                        imageVector = icon,
                        contentDescription = null,
                        tint = accentColor,
                        modifier = Modifier.size(17.dp)
                    )
                    Spacer(modifier = Modifier.width(7.dp))
                }
                Text(
                    text = label.orEmpty(),
                    color = MaterialTheme.colorScheme.onSurface,
                    fontWeight = FontWeight.Bold,
                    fontSize = 12.5.sp
                )
            }
        }
    }
}


/**
 * Material 3 Expressive Dual Selector Split Button (Season & Arc):
 * Reference: https://m3.material.io/components/split-button/overview
 * [ Season Button (16.dp, 4.dp) ] <3.dp gap> [ Arc Button (4.dp, 16.dp) ]
 */
@Composable
fun ExpressiveDualSelectorSplitButton(
    leftText: String,
    leftIcon: ImageVector = Icons.Default.Layers,
    onLeftClick: () -> Unit,
    rightText: String,
    rightIcon: ImageVector = Icons.Default.AutoStories,
    onRightClick: () -> Unit,
    modifier: Modifier = Modifier,
    leftAccent: Color = AccentOrange,
    rightAccent: Color = Color(0xFFB388FF),
    shape: androidx.compose.ui.graphics.Shape = RoundedCornerShape(14.dp)
) {
    val haptic = LocalHapticFeedback.current
    Row(
        verticalAlignment = Alignment.CenterVertically,
        modifier = modifier.height(34.dp)
    ) {
        // Left Button (Season): Asymmetric Pill Left (18.dp, 4.dp)
        Surface(
            shape = RoundedCornerShape(topStart = 18.dp, bottomStart = 18.dp, topEnd = 4.dp, bottomEnd = 4.dp),
            color = SurfaceDark,
            border = BorderStroke(1.dp, CardBorderDark),
            shadowElevation = 2.dp,
            modifier = Modifier
                .fillMaxHeight()
                .bouncyTouch(pressedScale = 0.94f)
                .clickable {
                    haptic.performHapticFeedback(HapticFeedbackType.LongPress)
                    onLeftClick()
                }
        ) {
            Row(
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(4.dp),
                modifier = Modifier.padding(start = 10.dp, end = 8.dp, top = 6.dp, bottom = 6.dp)
            ) {
                Icon(
                    imageVector = leftIcon,
                    contentDescription = null,
                    tint = leftAccent,
                    modifier = Modifier.size(13.dp)
                )
                Text(
                    text = leftText,
                    color = Color.White,
                    fontSize = 11.5.sp,
                    fontWeight = FontWeight.Bold,
                    maxLines = 1
                )
                Icon(
                    imageVector = Icons.Default.ArrowDropDown,
                    contentDescription = null,
                    tint = leftAccent,
                    modifier = Modifier.size(15.dp)
                )
            }
        }

        // M3 Expressive Split Gap (3.dp)
        Spacer(modifier = Modifier.width(3.dp))

        // Right Button (Arc): Asymmetric Pill Right (4.dp, 18.dp)
        Surface(
            shape = RoundedCornerShape(topStart = 4.dp, bottomStart = 4.dp, topEnd = 18.dp, bottomEnd = 18.dp),
            color = SurfaceDark,
            border = BorderStroke(1.dp, CardBorderDark),
            shadowElevation = 2.dp,
            modifier = Modifier
                .fillMaxHeight()
                .bouncyTouch(pressedScale = 0.94f)
                .clickable {
                    haptic.performHapticFeedback(HapticFeedbackType.LongPress)
                    onRightClick()
                }
        ) {
            Row(
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(4.dp),
                modifier = Modifier.padding(start = 8.dp, end = 10.dp, top = 6.dp, bottom = 6.dp)
            ) {
                Icon(
                    imageVector = rightIcon,
                    contentDescription = null,
                    tint = rightAccent,
                    modifier = Modifier.size(13.dp)
                )
                Text(
                    text = rightText,
                    color = Color.White,
                    fontSize = 11.5.sp,
                    fontWeight = FontWeight.Bold,
                    maxLines = 1
                )
                Icon(
                    imageVector = Icons.Default.ArrowDropDown,
                    contentDescription = null,
                    tint = rightAccent,
                    modifier = Modifier.size(15.dp)
                )
            }
        }
    }
}

/**
 * Material 3 Expressive Squircle Studio / Creator Button.
 * Features ultra-responsive 135° rotation and split tool tab navigation
 * separating Creator Studio (Overview, Links, Specs) from Studio Tools (Health, Vouchers, Backup).
 */
@OptIn(ExperimentalFoundationApi::class)
@Composable
fun ExpressiveStudioButton(
    isExpanded: Boolean,
    onToggleExpand: () -> Unit,
    onOpenCreatorStudio: () -> Unit,
    onOpenTools: () -> Unit,
    modifier: Modifier = Modifier
) {
    val haptic = LocalHapticFeedback.current
    var holdLabel by remember { mutableStateOf<String?>(null) }
    val scope = rememberCoroutineScope()
    var job by remember { mutableStateOf<Job?>(null) }

    // Smooth 135° Snap Rotation with spring physics (transforms '+' to '×')
    val rotation by animateFloatAsState(
        targetValue = if (isExpanded) 135f else 0f,
        animationSpec = spring(
            dampingRatio = 0.65f,
            stiffness = 500f
        ),
        label = "fab_rotation"
    )

    Column(
        horizontalAlignment = Alignment.End,
        verticalArrangement = Arrangement.spacedBy(10.dp),
        modifier = modifier
    ) {
        // Split Side Tool Tabs (Animate out when expanded)
        AnimatedVisibility(
            visible = isExpanded,
            enter = fadeIn(animationSpec = tween(150)) +
                    slideInVertically(
                        initialOffsetY = { it / 2 },
                        animationSpec = spring(dampingRatio = 0.68f, stiffness = 420f)
                    ) +
                    scaleIn(
                        initialScale = 0.85f,
                        animationSpec = spring(dampingRatio = 0.68f, stiffness = 420f)
                    ),
            exit = fadeOut(animationSpec = tween(100)) +
                   slideOutVertically(
                       targetOffsetY = { it / 3 },
                       animationSpec = tween(100)
                   ) +
                   scaleOut(targetScale = 0.85f, animationSpec = tween(100))
        ) {
            Column(
                horizontalAlignment = Alignment.End,
                verticalArrangement = Arrangement.spacedBy(10.dp)
            ) {
                // Pill 1: Creator Studio (3 Core Publication Tabs)
                StudioToolTabPill(
                    title = "Creator Studio",
                    subtitle = "Overview • Links • Specs",
                    icon = Icons.Default.Movie,
                    iconBackground = Brush.linearGradient(listOf(Color(0xFFE50914), Color(0xFFFF8F00))),
                    onClick = {
                        haptic.performHapticFeedback(HapticFeedbackType.LongPress)
                        onOpenCreatorStudio()
                    }
                )

                // Pill 2: Studio Tools (Dedicated Operations Suite)
                StudioToolTabPill(
                    title = "Studio Tools",
                    subtitle = "Health Inspector • VIP Vouchers • Backup",
                    icon = Icons.Default.Build,
                    iconBackground = Brush.linearGradient(listOf(Color(0xFF7C4DFF), Color(0xFF3F51B5))),
                    onClick = {
                        haptic.performHapticFeedback(HapticFeedbackType.LongPress)
                        onOpenTools()
                    }
                )
            }
        }

        ExpressiveHoldPopup(
            visible = holdLabel != null,
            label = holdLabel,
            icon = Icons.Default.Add,
            accentColor = AccentGold,
            modifier = Modifier.padding(bottom = 8.dp)
        )

        Surface(
            shape = RoundedCornerShape(18.dp),
            color = if (isExpanded) MaterialTheme.colorScheme.surfaceContainerHigh else MaterialTheme.colorScheme.primary,
            border = BorderStroke(1.dp, if (isExpanded) Color(0x66FFFFFF) else Color(0x55FFFFFF)),
            shadowElevation = 10.dp,
            tonalElevation = 6.dp,
            modifier = Modifier
                .size(54.dp)
                .bouncyTouch(pressedScale = 0.88f)
                .clip(RoundedCornerShape(18.dp))
                .combinedClickable(
                    onClick = {
                        haptic.performHapticFeedback(HapticFeedbackType.LongPress)
                        onToggleExpand()
                    },
                    onLongClick = {
                        haptic.performHapticFeedback(HapticFeedbackType.LongPress)
                        holdLabel = "Add Media & Studio Tools 🎬"
                        job?.cancel()
                        job = scope.launch {
                            delay(1800)
                            holdLabel = null
                        }
                    }
                )
        ) {
            Box(contentAlignment = Alignment.Center) {
                Icon(
                    imageVector = Icons.Default.Add,
                    contentDescription = if (isExpanded) "Close Studio Tools" else "Open Studio Tools",
                    tint = Color.White,
                    modifier = Modifier
                        .size(28.dp)
                        .graphicsLayer {
                            rotationZ = rotation
                        }
                )
            }
        }
    }
}

@Composable
private fun StudioToolTabPill(
    title: String,
    subtitle: String,
    icon: ImageVector,
    iconBackground: Brush,
    onClick: () -> Unit
) {
    Row(
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.End,
        modifier = Modifier
            .bouncyTouch(pressedScale = 0.94f)
            .clickable(onClick = onClick)
    ) {
        Surface(
            shape = RoundedCornerShape(14.dp),
            color = Color(0xEE1C1C26),
            border = BorderStroke(1.dp, Color(0x33FFFFFF)),
            shadowElevation = 8.dp
        ) {
            Column(
                horizontalAlignment = Alignment.End,
                modifier = Modifier.padding(horizontal = 12.dp, vertical = 6.dp)
            ) {
                Text(
                    text = title,
                    style = MaterialTheme.typography.titleSmall.copy(
                        fontWeight = FontWeight.Bold,
                        color = Color.White
                    )
                )
                Text(
                    text = subtitle,
                    style = MaterialTheme.typography.bodySmall.copy(
                        fontSize = 10.sp,
                        color = Color(0xAAFFFFFF)
                    )
                )
            }
        }
        Spacer(modifier = Modifier.width(10.dp))
        Box(
            modifier = Modifier
                .size(46.dp)
                .clip(RoundedCornerShape(16.dp))
                .background(iconBackground),
            contentAlignment = Alignment.Center
        ) {
            Icon(
                imageVector = icon,
                contentDescription = title,
                tint = Color.White,
                modifier = Modifier.size(22.dp)
            )
        }
    }
}

/** Backward compatibility overload */
@Composable
fun ExpressiveStudioButton(
    onClick: () -> Unit,
    modifier: Modifier = Modifier
) {
    var expanded by remember { mutableStateOf(false) }
    ExpressiveStudioButton(
        isExpanded = expanded,
        onToggleExpand = { expanded = !expanded },
        onOpenCreatorStudio = {
            expanded = false
            onClick()
        },
        onOpenTools = {
            expanded = false
            onClick()
        },
        modifier = modifier
    )
}

