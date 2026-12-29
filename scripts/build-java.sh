#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
JAVA_ROOT="$ROOT_DIR/src/java/EasyChat"
OUT_CLASSES="$JAVA_ROOT/out/classes"
ASSETS_OUT="$OUT_CLASSES/assets"
ARTIFACTS_DIR="$ROOT_DIR/artifacts"

rm -rf "$OUT_CLASSES"
mkdir -p "$ASSETS_OUT" "$ARTIFACTS_DIR"

cp "$ROOT_DIR/src/EasyChat/Assets/easychat-logo.png" "$ASSETS_OUT/easychat-logo.png"
cp "$ROOT_DIR/src/EasyChat/Assets/button-46.wav" "$ASSETS_OUT/button-46.wav"

find "$JAVA_ROOT/src" -name '*.java' > "$JAVA_ROOT/out/sources.txt"
javac --release 17 -encoding UTF-8 -d "$OUT_CLASSES" @"$JAVA_ROOT/out/sources.txt"

printf "Main-Class: com.easychat.EasyChatApp\n" > "$JAVA_ROOT/out/MANIFEST.MF"
jar cfm "$ARTIFACTS_DIR/EasyChat-v1.0.0-crossplatform.jar" "$JAVA_ROOT/out/MANIFEST.MF" -C "$OUT_CLASSES" .
cp "$ARTIFACTS_DIR/EasyChat-v1.0.0-crossplatform.jar" "$ARTIFACTS_DIR/EasyChat.jar"

echo "Built $ARTIFACTS_DIR/EasyChat.jar"
