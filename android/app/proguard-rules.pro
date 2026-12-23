# ============================================================
# StreamHub ProGuard / R8 rules
# Applied only to release builds (debug uses no minification).
# ============================================================

# --- Preserve attributes needed for reflection & serialization ---
-keepattributes *Annotation*, InnerClasses, Signature, Exceptions, EnclosingMethod
-keepattributes RuntimeVisibleAnnotations, RuntimeVisibleParameterAnnotations
-keepattributes RuntimeInvisibleAnnotations, RuntimeInvisibleParameterAnnotations
-keepattributes SourceFile, LineNumberTable
-renamesourcefileattribute SourceFile

# --- Kotlin metadata (coroutines, reflection) ---
-keep class kotlin.Metadata { *; }
-keepclassmembers class kotlinx.coroutines.** { volatile <fields>; }
-keep class kotlinx.coroutines.android.AndroidExceptionPreHandler {*;}
-keep class kotlinx.coroutines.android.AndroidDispatcherFactory {*;}

# --- Retrofit ---
-keepclassmembers,allowshrinking,allowobfuscation interface * {
    @retrofit2.http.* <methods>;
}
-keep,allowobfuscation,allowshrinking interface retrofit2.Call
-keep,allowobfuscation,allowshrinking class retrofit2.Response
-keep,allowobfuscation,allowshrinking class kotlin.coroutines.Continuation

# --- Gson model classes (must preserve field names for JSON deserialization) ---
# Keep all API DTOs — Gson reads fields by name via reflection.
-keep class com.streamhub.app.data.api.** { *; }
# Keep all domain models — Gson/Cloudflare Edge JSON deserialization uses reflection.
-keep class com.streamhub.app.data.models.** { *; }
# Keep backup & bundle importer classes for JSON serialization
-keep class com.streamhub.app.data.importer.** { *; }

# --- Gson & TypeToken (preserve generics and reflection for deserialization) ---
-keep class com.google.gson.** { *; }
-keep class * extends com.google.gson.reflect.TypeToken
-keepclassmembers class * extends com.google.gson.reflect.TypeToken { *; }

# Per-field @SerializedName safety net
-keepclassmembers class * {
    @com.google.gson.annotations.SerializedName <fields>;
}


# --- OkHttp / Okio ---
-dontwarn okhttp3.**
-dontwarn okio.**
-dontwarn javax.annotation.**

# --- Coil ---
-dontwarn coil.**

# --- Media3 (has consumer rules, but be explicit) ---
-dontwarn androidx.media3.**

# --- BuildConfig (keep only non-secret build metadata) ---
-keepclassmembers class com.streamhub.app.BuildConfig {
    static final boolean DEBUG;
    static final boolean DEBUG_LOGGING;
    static final int VERSION_CODE;
    static final java.lang.String VERSION_NAME;
}

# --- Remove verbose/debug/info logging in release (keep warn & error for crash diagnostics) ---
-assumenosideeffects class android.util.Log {
    public static *** v(...);
    public static *** d(...);
    public static *** i(...);
}

# --- ZXing ---
-keep class com.google.zxing.** { *; }
-dontwarn com.google.zxing.**

# --- StateFlow & Gson DTO classes (must preserve field names in R8 release builds) ---
-keep class com.streamhub.app.data.SubtitleConfig { *; }
-keep class com.streamhub.app.data.HomeLayoutConfig { *; }
-keep class com.streamhub.app.data.PlayerSettings { *; }
-keep class com.streamhub.app.data.SpeedTestState { *; }
-keep class com.streamhub.app.data.SpeedTestState$* { *; }
-keep class com.streamhub.app.data.UpdateState { *; }
-keep class com.streamhub.app.data.UpdateState$* { *; }
-keep class com.streamhub.app.data.UpdateInfo { *; }
-keep class com.streamhub.app.data.DownloadedItem { *; }
-keep class com.streamhub.app.data.CloudSyncManager$* { *; }
-keep class com.streamhub.app.data.AppBackupPayload { *; }
-keep class com.streamhub.app.data.AppBackupHeader { *; }
-keep class com.streamhub.app.data.AppBackupSummary { *; }
-keep class com.streamhub.app.data.BackupInspectionResult { *; }
-keep class com.streamhub.app.data.MyListItem { *; }
-keep class com.streamhub.app.data.UserProfile { *; }
-keep class com.streamhub.app.data.DownloadSettings { *; }
-keep class com.streamhub.app.data.Audit* { *; }
-keep class com.streamhub.app.data.DeviceAuditSnapshot { *; }
-keep class com.streamhub.app.data.api.CatalogEdgeClient$ServerAuthResult { *; }
-keep class com.streamhub.app.ui.theme.AppThemeAccent { *; }

# --- NewPipeExtractor & Rhino JS Engine ---
-keep class org.schabi.newpipe.extractor.** { *; }
-keep class org.mozilla.javascript.** { *; }
-keep class org.mozilla.classfile.** { *; }
-dontwarn org.schabi.newpipe.extractor.**
-dontwarn org.mozilla.javascript.**
-dontwarn org.mozilla.classfile.**
# --- Jetpack Compose Runtime & UI ---
-keep class androidx.compose.** { *; }
-dontwarn androidx.compose.**
-keep class androidx.compose.runtime.** { *; }
-keepclassmembers class * extends androidx.compose.runtime.** { *; }
-keep class com.streamhub.app.ui.components.AdminEditor* { *; }
-keep class com.streamhub.app.ui.components.AdminEditor*Kt* { *; }
-keep class com.streamhub.app.ui.components.Admin*TabKt* { *; }
-keep class com.streamhub.app.ui.components.**Dialog* { *; }
-keep class com.streamhub.app.ui.components.**Dialog*Kt* { *; }

# --- Media3 OkHttp & ExoPlayer ---
-keep class androidx.media3.datasource.okhttp.** { *; }
-dontwarn androidx.media3.datasource.okhttp.**

# --- SmartMatroskaExtractor Reflection & Media3 Extractor Package ---
-keep class com.streamhub.app.player.extractor.** { *; }
-keep class androidx.media3.extractor.** { *; }
-dontwarn androidx.media3.extractor.**

