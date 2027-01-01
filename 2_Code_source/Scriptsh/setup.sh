#!/bin/bash

if [[ "${1:-}" == "--prepare-modloader" ]]; then
  set -euo pipefail
  trap 'rm -f -- "$0"' EXIT

  requested_loader="${2:-}"
  requested_version="${3:-}"
  if [[ -z "$requested_loader" || -z "$requested_version" ]]; then
    echo '[Loader] No loader version was identified in the selected server pack; preserving its launch script.'
    rm -f -- .serverhome-loader-args .serverhome-loader-jar
    exit 0
  fi

  case "$requested_loader" in
    neoforge)
      expected_args="libraries/net/neoforged/neoforge/${requested_version}/unix_args.txt"
      expected_jar="./neoforge-${requested_version}.jar"
      installer="./neoforge-${requested_version}-installer.jar"
      installer_url="https://maven.neoforged.net/releases/net/neoforged/neoforge/${requested_version}/neoforge-${requested_version}-installer.jar"
      ;;
    forge)
      expected_args="libraries/net/minecraftforge/forge/${requested_version}/unix_args.txt"
      expected_jar="./forge-${requested_version}.jar"
      installer="./forge-${requested_version}-installer.jar"
      installer_url="https://maven.minecraftforge.net/net/minecraftforge/forge/${requested_version}/forge-${requested_version}-installer.jar"
      ;;
    *)
      echo "[Loader Error] Unsupported loader type: $requested_loader" >&2
      exit 1
      ;;
  esac

  existing_args=$(find . -type f -path "*/$expected_args" -print -quit)
  existing_jar=$(find . -type f -name "$(basename -- "$expected_jar")" -print -quit)
  if [[ -n "$existing_args" ]]; then
    echo "[Loader] Found the requested $requested_loader $requested_version server files at $existing_args; skipping loader installation."
  elif [[ -n "$existing_jar" ]]; then
    echo "[Loader] Found the requested $requested_loader $requested_version server JAR at $existing_jar; skipping loader installation."
  else
    if [[ ! -f "$installer" ]]; then
      echo "[Loader] Downloading $requested_loader $requested_version installer."
      curl -fL --retry 3 -o "$installer" "$installer_url"
    fi
    echo "[Loader] Installing the requested $requested_loader $requested_version server files."
    case "$requested_loader" in
      neoforge) timeout --signal=TERM --kill-after=10s 900s java -jar "$installer" -installServer </dev/null ;;
      forge) timeout --signal=TERM --kill-after=10s 900s java -jar "$installer" --installServer </dev/null ;;
    esac
    existing_args=$(find . -type f -path "*/$expected_args" -print -quit)
    existing_jar=$(find . -type f -name "$(basename -- "$expected_jar")" -print -quit)
  fi

  if [[ -n "$existing_args" && -f "$existing_args" ]]; then
    printf '%s\n' "$existing_args" > .serverhome-loader-args
    rm -f -- .serverhome-loader-jar
  elif [[ -n "$existing_jar" && -f "$existing_jar" ]]; then
    printf '%s\n' "$existing_jar" > .serverhome-loader-jar
    rm -f -- .serverhome-loader-args
  else
    echo "[Loader Error] $requested_loader $requested_version installer did not create its expected server files." >&2
    exit 1
  fi

  cat > start.sh <<'SERVERHOME_LOADER_START'
#!/usr/bin/env bash
set -euo pipefail
cd -- "$(dirname -- "$0")"
JVM_ARGS=()
if [[ -f user_jvm_args.txt ]]; then
  while IFS= read -r arg || [[ -n "$arg" ]]; do
    [[ -z "$arg" || "$arg" == \#* ]] && continue
    read -r -a ARG_PARTS <<< "$arg"
    JVM_ARGS+=("${ARG_PARTS[@]}")
  done < user_jvm_args.txt
fi
PREFERRED_LOADER_ARGS=""
if [[ -f .serverhome-loader-args ]]; then
  IFS= read -r PREFERRED_LOADER_ARGS < .serverhome-loader-args
fi
if [[ -n "$PREFERRED_LOADER_ARGS" && -f "$PREFERRED_LOADER_ARGS" ]]; then
  exec java "${JVM_ARGS[@]}" @"$PREFERRED_LOADER_ARGS" nogui
fi
PREFERRED_LOADER_JAR=""
if [[ -f .serverhome-loader-jar ]]; then
  IFS= read -r PREFERRED_LOADER_JAR < .serverhome-loader-jar
fi
if [[ -n "$PREFERRED_LOADER_JAR" && -f "$PREFERRED_LOADER_JAR" ]]; then
  exec java "${JVM_ARGS[@]}" -jar "$PREFERRED_LOADER_JAR" nogui
fi
NEOFORGE_ARGS=$(find libraries/net/neoforged/neoforge -type f -name unix_args.txt -print 2>/dev/null | sort -V | tail -n 1 || true)
FORGE_ARGS=$(find libraries/net/minecraftforge/forge -type f -name unix_args.txt -print 2>/dev/null | sort -V | tail -n 1 || true)
if [[ -n "$NEOFORGE_ARGS" ]]; then
  exec java "${JVM_ARGS[@]}" @"$NEOFORGE_ARGS" nogui
elif [[ -n "$FORGE_ARGS" ]]; then
  exec java "${JVM_ARGS[@]}" @"$FORGE_ARGS" nogui
fi
LOADER_JAR=$(find . -maxdepth 1 -type f \( -name 'forge-*.jar' -o -name 'neoforge-*.jar' \) ! -iname '*installer*' -print | sort -V | tail -n 1 || true)
if [[ -n "$LOADER_JAR" ]]; then
  exec java "${JVM_ARGS[@]}" -jar "$LOADER_JAR" nogui
fi
echo '[Error] Forge/NeoForge launch files are missing. Re-run the loader installer before starting the server.' >&2
exit 1
SERVERHOME_LOADER_START
  chmod +x start.sh
  echo '[Loader] Forge/NeoForge server files are ready.'
  exit 0
fi

VERSION_MANIFEST_URL="https://launchermeta.mojang.com/mc/game/version_manifest.json"

if ! command -v java >/dev/null 2>&1; then
  echo "Java not found. Installing Java 17..."
  sudo apt-get update -y
  sudo apt-get install -y openjdk-17-jre
else
  echo "Java is already installed: $(java -version 2>&1 | head -n 1)"
fi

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

