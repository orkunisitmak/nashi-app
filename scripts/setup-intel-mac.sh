#!/usr/bin/env bash
set -euo pipefail
scripts/setup-exiftool.sh
swift build --product Nashi
scripts/build-app.sh release
TOOLS_DIR="build/Nashi.app/Contents/Resources/Tools"
mkdir -p "$TOOLS_DIR"
curl -fsSL $(printf "https://%s/%s/%s/%s/%s/%s/%s" "github.com" "eugeneware" "ffmpeg-static" "releases" "latest" "download" "ffmpeg-darwin-x64") -o "$TOOLS_DIR/ffmpeg"
curl -fsSL $(printf "https://%s/%s/%s/%s/%s/%s/%s" "github.com" "eugeneware" "ffmpeg-static" "releases" "latest" "download" "ffprobe-darwin-x64") -o "$TOOLS_DIR/ffprobe"
curl -fsSL $(printf "https://%s/%s/%s/%s/%s/%s/%s" "github.com" "yt-dlp" "yt-dlp" "releases" "latest" "download" "yt-dlp_macos") -o "$TOOLS_DIR/yt-dlp"
curl -fsSL $(printf "https://%s/%s/%s/%s/%s/%s/%s" "github.com" "denoland" "deno" "releases" "latest" "download" "deno-x86_64-apple-darwin.zip") -o /tmp/deno.zip
unzip -o /tmp/deno.zip -d "$TOOLS_DIR/" && rm -f /tmp/deno.zip
chmod +x "$TOOLS_DIR/ffmpeg" "$TOOLS_DIR/ffprobe" "$TOOLS_DIR/yt-dlp" "$TOOLS_DIR/deno"
