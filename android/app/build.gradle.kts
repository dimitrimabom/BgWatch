// Appli Android de BgWatch : reçoit les notifications du PC sur le même Wi-Fi (2.10).
// Version : celle de BgWatch, passée par la publication (-PbgwVersion=2.10.0) ; 0.0.0 en local.
val bgwVersion = (findProperty("bgwVersion") as String?) ?: "0.0.0"
val parts = bgwVersion.split(".").map { it.toIntOrNull() ?: 0 } + listOf(0, 0, 0)

plugins {
    id("com.android.application")
}

android {
    namespace = "dev.altplus.bgwatch"
    compileSdk = 36

    defaultConfig {
        applicationId = "dev.altplus.bgwatch"
        minSdk = 26
        targetSdk = 36
        versionCode = maxOf(1, parts[0] * 10000 + parts[1] * 100 + parts[2])
        versionName = bgwVersion
    }

    // Signature de publication : clé fournie par GitHub Actions (secrets). Sans elle, la clé de débogage (essais locaux).
    val ks = System.getenv("BGW_KEYSTORE")
    signingConfigs {
        if (ks != null) create("release") {
            storeFile = file(ks)
            storePassword = System.getenv("BGW_KEYSTORE_PASSWORD")
            keyAlias = System.getenv("BGW_KEY_ALIAS")
            keyPassword = System.getenv("BGW_KEY_PASSWORD")
        }
    }

    buildTypes {
        release {
            isMinifyEnabled = true
            isShrinkResources = true
            proguardFiles(getDefaultProguardFile("proguard-android-optimize.txt"), "proguard-rules.pro")
            signingConfig = if (ks != null) signingConfigs.getByName("release") else signingConfigs.getByName("debug")
        }
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
}

dependencies {
    // Lecteur de QR code fourni par les services Google Play : pas d'autorisation d'appareil photo pour l'appli.
    implementation("com.google.android.gms:play-services-code-scanner:16.1.0")
}
