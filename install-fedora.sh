#!/usr/bin/env bash
set -euo pipefail

if [[ ! -r /etc/fedora-release ]]; then
    echo "This installer is intended for Fedora Linux." >&2
    exit 1
fi

if ! command -v dotnet >/dev/null 2>&1 ||
   ! dotnet --list-sdks | grep -qE '^10\.'; then
    echo ".NET 10 SDK is required to build Indoor Ride." >&2
    echo "Install it from Microsoft's Fedora repository, then rerun this script." >&2
    exit 1
fi

for command_name in bluetoothctl busctl; do
    if ! command -v "$command_name" >/dev/null 2>&1; then
        echo "Missing required command: $command_name" >&2
        echo "Install the Fedora packages bluez and systemd, then rerun this script." >&2
        exit 1
    fi
done

case "$(uname -m)" in
    x86_64) runtime_id=linux-x64 ;;
    aarch64|arm64) runtime_id=linux-arm64 ;;
    *)
        echo "Unsupported CPU architecture: $(uname -m)" >&2
        exit 1
        ;;
esac

script_dir="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
app_dir="${HOME}/.local/lib/indoor-ride"
launcher_dir="${HOME}/.local/bin"
applications_dir="${XDG_DATA_HOME:-${HOME}/.local/share}/applications"
icons_dir="${XDG_DATA_HOME:-${HOME}/.local/share}/icons/hicolor/256x256/apps"
publish_dir="${script_dir}/bin/Release/net10.0/${runtime_id}/publish"

dotnet publish "${script_dir}/IndoorRide.csproj" \
    --configuration Release \
    --runtime "$runtime_id" \
    --self-contained true \
    --output "$publish_dir"

mkdir -p "$app_dir" "$launcher_dir" "$applications_dir" "$icons_dir"
cp -a "${publish_dir}/." "${app_dir}/"
install -m 755 /dev/null "${launcher_dir}/indoor-ride"
cat > "${launcher_dir}/indoor-ride" <<EOF
#!/usr/bin/env sh
exec "${app_dir}/IndoorRide" "\$@"
EOF
install -m 644 "${script_dir}/Assets/indoor-ride-icon.png" \
    "${icons_dir}/indoor-ride.png"

desktop_exec="${launcher_dir}/indoor-ride"
desktop_exec="${desktop_exec//\\/\\\\}"
desktop_exec="${desktop_exec//\"/\\\"}"
cat > "${applications_dir}/indoor-ride.desktop" <<EOF
[Desktop Entry]
Version=1.0
Type=Application
Name=Indoor Ride
Comment=Indoor-Bike verbinden und Fahrten als TCX speichern
Exec="${desktop_exec}"
Icon=indoor-ride
Terminal=false
Categories=Utility;
StartupWMClass=IndoorRide
EOF

echo "Indoor Ride was installed."
echo "Start it from the application menu or run: ${launcher_dir}/indoor-ride"
echo "Settings remain in ~/.config/indoor-ride; logs remain in ~/.local/share/indoor-ride."
