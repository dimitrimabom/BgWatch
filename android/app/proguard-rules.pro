# Scanner de QR code (ML Kit via les services Google Play) : ML Kit retrouve ses composants
# par réflexion. Sans ces règles, R8 les retire et « Scanner » fait planter l'appli (2.10.0).
-keep class com.google.mlkit.** { *; }
-keep class com.google.android.gms.internal.mlkit_code_scanner.** { *; }
-keep class * implements com.google.firebase.components.ComponentRegistrar { <init>(); }
