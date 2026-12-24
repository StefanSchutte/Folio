#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
BIN_DIR="${HOME}/.local/bin"
APP_DIR="${HOME}/.local/share/applications"
ICON_DIR="${HOME}/.local/share/icons/hicolor/256x256/apps"

mkdir -p "${BIN_DIR}" "${APP_DIR}" "${ICON_DIR}"
install -m 755 "${SCRIPT_DIR}/Folio" "${BIN_DIR}/folio"
install -m 644 "${SCRIPT_DIR}/folio.png" "${ICON_DIR}/folio.png"

cat > "${APP_DIR}/folio.desktop" <<EOF
[Desktop Entry]
Name=Folio
Comment=Cross-Platform Document, Office, PDF & Design Suite
Exec=${BIN_DIR}/folio %F
Icon=${ICON_DIR}/folio.png
Terminal=false
Type=Application
Categories=Office;Graphics;Utility;
MimeType=application/pdf;application/vnd.openxmlformats-officedocument.wordprocessingml.document;application/vnd.openxmlformats-officedocument.spreadsheetml.sheet;application/vnd.openxmlformats-officedocument.presentationml.presentation;text/markdown;image/svg+xml;
EOF

echo "Installed Folio to ${BIN_DIR}/folio and created desktop launcher."
echo "Make sure ${BIN_DIR} is in your PATH, or launch Folio from your Applications menu."
