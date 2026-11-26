#!/usr/bin/env bash
set -euo pipefail

app_id="io.github.gruenwaldt.IndoorRide"
runtime_version="25.08"
branch="stable"

if ! command -v dotnet >/dev/null 2>&1; then
    echo ".NET 10 SDK is required to build the Flatpak." >&2
    exit 1
fi

if ! dotnet --list-sdks | grep -qE '^10\.'; then
    echo ".NET 10 SDK is required to build the Flatpak." >&2
    exit 1
fi

flatpak_command=()
if command -v flatpak >/dev/null 2>&1; then
    flatpak_command=("$(command -v flatpak)")
elif command -v flatpak-spawn >/dev/null 2>&1 &&
     flatpak-spawn --host flatpak --version >/dev/null 2>&1; then
    flatpak_command=("$(command -v flatpak-spawn)" --host flatpak)
else
    echo "Required command not found: flatpak (also unavailable on the host)." >&2
    exit 1
fi

flatpak_builder_command=()
if command -v flatpak-builder >/dev/null 2>&1; then
    flatpak_builder_command=("$(command -v flatpak-builder)")
elif command -v flatpak-spawn >/dev/null 2>&1 &&
     flatpak-spawn --host flatpak-builder --version >/dev/null 2>&1; then
    flatpak_builder_command=("$(command -v flatpak-spawn)" --host flatpak-builder)
else
    echo "Required command not found: flatpak-builder (also unavailable on the host)." >&2
    exit 1
fi

run_flatpak() {
    "${flatpak_command[@]}" "$@"
}

run_flatpak_builder() {
    "${flatpak_builder_command[@]}" "$@"
}

if ! run_flatpak info "org.freedesktop.Sdk//${runtime_version}" >/dev/null 2>&1 ||
   ! run_flatpak info "org.freedesktop.Platform//${runtime_version}" >/dev/null 2>&1; then
    echo "Install the Flatpak SDK and runtime first:" >&2
    echo "  ${flatpak_command[*]} install flathub org.freedesktop.Sdk//${runtime_version} org.freedesktop.Platform//${runtime_version}" >&2
    exit 1
fi

case "$(uname -m)" in
    x86_64) runtime_id=linux-x64; flatpak_arch=x86_64 ;;
    aarch64|arm64) runtime_id=linux-arm64; flatpak_arch=aarch64 ;;
    *)
        echo "Unsupported CPU architecture: $(uname -m)" >&2
        exit 1
        ;;
esac

script_dir="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
work_dir="${script_dir}/.flatpak-build"
staging_dir="${work_dir}/staging"
manifest="${work_dir}/manifest.json"
repo_dir="${work_dir}/repo"
build_dir="${work_dir}/build"
output_dir="${script_dir}/dist"
bundle="${output_dir}/${app_id}-${flatpak_arch}.flatpak"

mkdir -p "$staging_dir" "$repo_dir" "$output_dir"
dotnet publish "${script_dir}/IndoorRide.csproj" \
    --configuration Release \
    --runtime "$runtime_id" \
    --self-contained true \
    --output "$staging_dir"

mkdir -p "${staging_dir}/Assets"
install -m 644 "${script_dir}/Assets/indoor-ride-icon.png" \
    "${staging_dir}/Assets/indoor-ride-icon.png"
mkdir -p "${staging_dir}/host-tools"
cat > "${staging_dir}/host-tools/bluetoothctl" <<'EOF'
#!/usr/bin/env sh
exec flatpak-spawn --host bluetoothctl "$@"
EOF
cat > "${staging_dir}/host-tools/busctl" <<'EOF'
#!/usr/bin/env sh
exec flatpak-spawn --host busctl "$@"
EOF
chmod 755 "${staging_dir}/host-tools/bluetoothctl" "${staging_dir}/host-tools/busctl"

cat > "${staging_dir}/indoor-ride-launcher" <<'EOF'
#!/usr/bin/env sh
export PATH="/app/lib/indoor-ride/host-tools:/app/bin:$PATH"
exec /app/lib/indoor-ride/IndoorRide "$@"
EOF
chmod 755 "${staging_dir}/indoor-ride-launcher"

cat > "${staging_dir}/${app_id}.desktop" <<EOF
[Desktop Entry]
Version=1.0
Type=Application
Name=Indoor Ride
Comment=Indoor-Bike verbinden und Fahrten als TCX speichern
Exec=indoor-ride-launcher
Icon=${app_id}
Terminal=false
Categories=Utility;
StartupWMClass=IndoorRide
EOF

cat > "$manifest" <<EOF
{
  "app-id": "${app_id}",
  "runtime": "org.freedesktop.Platform",
  "runtime-version": "${runtime_version}",
  "sdk": "org.freedesktop.Sdk",
  "command": "indoor-ride-launcher",
  "finish-args": [
    "--share=ipc",
    "--socket=x11",
    "--socket=wayland",
    "--device=dri",
    "--system-talk-name=org.bluez",
    "--talk-name=org.freedesktop.Flatpak",
    "--filesystem=xdg-download:rw",
    "--filesystem=xdg-config/indoor-ride:rw",
    "--filesystem=xdg-data/indoor-ride:rw"
  ],
  "modules": [
    {
      "name": "indoor-ride",
      "buildsystem": "simple",
      "build-commands": [
        "install -d /app/lib/indoor-ride /app/bin /app/share/applications /app/share/icons/hicolor/256x256/apps",
        "cp -a . /app/lib/indoor-ride/",
        "install -m 755 indoor-ride-launcher /app/bin/indoor-ride-launcher",
        "install -m 644 ${app_id}.desktop /app/share/applications/${app_id}.desktop",
        "install -m 644 Assets/indoor-ride-icon.png /app/share/icons/hicolor/256x256/apps/${app_id}.png"
      ],
      "sources": [
        {
          "type": "dir",
          "path": "staging"
        }
      ]
    }
  ]
}
EOF

run_flatpak_builder \
    --force-clean \
    --default-branch="$branch" \
    --arch="$flatpak_arch" \
    --repo="$repo_dir" \
    "$build_dir" \
    "$manifest"
run_flatpak build-bundle "$repo_dir" "$bundle" "$app_id" "$branch"

echo "Flatpak bundle created: ${bundle}"
echo "Install locally with: flatpak install --user --bundle \"${bundle}\""
echo "The app uses flatpak-spawn --host for bluetoothctl and busctl."
