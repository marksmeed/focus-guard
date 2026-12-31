import org.jetbrains.kotlin.gradle.dsl.JvmTarget

plugins {
    id("com.android.application")
    id("org.jetbrains.kotlin.android")
}

android {
    namespace = "uk.focuscollie.app"
    compileSdk = 36
    defaultConfig {
        applicationId = "uk.focuscollie.app" // Can't be changed once the app is in Google Play.
        minSdk = 29
        targetSdk = 36
        versionCode = 2 // Up by one for each upload to Google Play.
        versionName = "1.0.0"
    }
    buildFeatures { buildConfig = true }
    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
    buildTypes {
        release {
            isMinifyEnabled = true
            proguardFiles(getDefaultProguardFile("proguard-android-optimize.txt"), "proguard-rules.pro")
        }
    }
    lint { warningsAsErrors = false; abortOnError = true }
}

kotlin { compilerOptions { jvmTarget = JvmTarget.JVM_17 } }

// The page inside the app, put together from phone/, ios/Web and android/Web. Needs Node.
abstract class BuildPage @Inject constructor(private val runner: ExecOperations) : DefaultTask() {
    @get:InputFiles @get:PathSensitive(PathSensitivity.RELATIVE) abstract val from: ConfigurableFileCollection
    @get:Internal abstract val script: RegularFileProperty
    @get:OutputDirectory abstract val out: DirectoryProperty

    @TaskAction fun build() { runner.exec { commandLine("node", script.get().asFile.path, out.get().dir("web").asFile.path) } }
}
val buildPage = tasks.register<BuildPage>("buildPage") {
    from.from(rootDir.resolve("../phone"), rootDir.resolve("../ios/Web"), rootDir.resolve("../ios/build-web.mjs"), rootDir.resolve("Web"), rootDir.resolve("build-web.mjs"))
    script = rootDir.resolve("build-web.mjs")
}
androidComponents { onVariants { it.sources.assets?.addGeneratedSourceDirectory(buildPage, BuildPage::out) } }

// The app itself uses nothing but Android and Kotlin.
dependencies {
    testImplementation("junit:junit:4.13.2")
    testImplementation("org.json:json:20240303")
}
