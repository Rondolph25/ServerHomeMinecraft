#!/bin/bash

VERSION_MANIFEST_URL="https://launchermeta.mojang.com/mc/game/version_manifest.json"

if [ -z "$1" ]; then
  VERSION=$(curl -s "$VERSION_MANIFEST_URL" | jq -r '.latest.release')
  echo "No version specified. Using the latest release: $VERSION"
else
  VERSION="$1"
  echo "Downloading Minecraft version $VERSION..."
fi

VERSION_URL=$(curl -s "$VERSION_MANIFEST_URL" | jq -r --arg VERSION "$VERSION" '.versions[] | select(.id == $VERSION) | .url')

if [ -z "$VERSION_URL" ]; then
  echo "Version $VERSION was not found."
  exit 1
fi

SERVER_URL=$(curl -fsSL "$VERSION_URL" | jq -r '.downloads.server.url // empty')

if [ -z "$SERVER_URL" ]; then
  echo "No dedicated server download is available for Minecraft $VERSION."
  exit 1
fi

curl -fL --retry 3 -o server.jar "$SERVER_URL"

echo "eula=true" > eula.txt

if [ ! -f user_jvm_args.txt ]; then
  printf '%s\n' '-Xms1G' '-Xmx4G' > user_jvm_args.txt
fi

cat <<'START_SCRIPT' > start.sh
#!/bin/bash
cd -- "$(dirname -- "$0")"
JVM_ARGS=()
if [ -f user_jvm_args.txt ]; then
  while IFS= read -r arg || [ -n "$arg" ]; do
    [ -z "$arg" ] && continue
    case "$arg" in '#'*) continue ;; esac
    JVM_ARGS+=("$arg")
  done < user_jvm_args.txt
fi
exec java "${JVM_ARGS[@]}" -jar server.jar nogui
START_SCRIPT

chmod +x start.sh

echo "Installation complete for version $VERSION. Run ./start.sh to start the server."
