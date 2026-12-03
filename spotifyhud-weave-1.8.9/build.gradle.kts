plugins {
    id("net.weavemc.gradle") version "1.3.3"
}

group = "dev.spotifyhud"
version = project.property("mod_version") as String

weave {
    configure {
        name = "SpotifyHUD"
        modId = "spotifyhud"
        entryPoints = listOf("dev.spotifyhud.SpotifyHudWeave")
        mcpMappings()
    }
    version("1.8.9")
}

repositories {
    maven("https://repo.spongepowered.org/maven/")
    maven("https://gitlab.com/api/v4/projects/80566527/packages/maven")
}

dependencies {
    implementation("net.weavemc:loader:1.3.3")
    implementation("net.weavemc:internals:1.3.3")
    implementation("net.weavemc.api:api:1.3.3")
    implementation("net.weavemc.api:api-v1_8:1.3.3")
}

java {
    toolchain {
        languageVersion.set(JavaLanguageVersion.of(8))
    }
}
