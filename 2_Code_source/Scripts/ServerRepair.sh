#!/bin/bash
# Réparation d'un serveur Forge / NeoForge dont les bibliothèques (libraries/) ou le lanceur sont absents.
# Usage : ServerRepair.sh inspect <dossier>
#         ServerRepair.sh repair <dossier> <type> <version> <java> [installateur]   (mot de passe sudo sur l'entrée standard)
# Les lignes « @@... » sont des codes que l'application traduit ; le reste est la sortie brute de l'installateur.

mode=$1
dir=$2

find_launcher() {
  if [ -f start.sh ]; then echo start.sh; elif [ -f run.sh ]; then echo run.sh; fi
}

# Fichiers référencés par le lanceur (@arguments.txt, *.jar) qui n'existent pas.
find_missing() {
  local s body a j
  s=$(find_launcher)
  [ -n "$s" ] || return 0
  body=$(tr -d '\r' < "$s" | grep -v '^[[:space:]]*#')
  for a in $(printf '%s\n' "$body" | grep -o '@[^ "]*' | tr -d '@' | sort -u); do
	case "$a" in
	  user_jvm_args.txt|./user_jvm_args.txt) continue ;;
	  *.txt|*.args) [ -e "$a" ] || echo "$a" ;;
	esac
  done
  for j in $(printf '%s\n' "$body" | grep -oE '(^|[ "=])[A-Za-z0-9_./-]+\.jar' | sed 's/^[ "=]//' | sort -u); do
	[ -e "$j" ] || echo "$j"
  done
}

cd -- "$dir" 2>/dev/null || { echo '@@ERR NODIR'; exit 1; }

if [ "$mode" = inspect ]; then
  echo "LAUNCHER $(find_launcher)"
  find_missing | while IFS= read -r m; do echo "MISSING $m"; done
  if [ -d libraries/net ]; then echo 'LIBRARIES 1'; else echo 'LIBRARIES 0'; fi
  candidate=$(find . -maxdepth 1 -type f -iregex '\./\(startserver\|start[-_]server\|serverstart\|server[-_]start\|launchserver\|launch[-_]server\|launch\|startup\)\.sh' 2>/dev/null | head -n 1)
  [ -z "$candidate" ] || echo 'CANDIDATE 1'
  find . -maxdepth 2 -type f -iname '*installer*.jar' 2>/dev/null | sed 's|^\./||' | head -n 10 | while IFS= read -r f; do echo "INSTALLER $f"; done
  exit 0
fi

kind=$3
ver=$4
jv=$5
inst=$6
IFS= read -r PW

sudo_run() { printf '%s\n' "$PW" | sudo -S -k -p '' "$@"; }
find_java() { update-alternatives --list java 2>/dev/null | grep -E "/java-${jv}-openjdk[^/]*/(jre/)?bin/java$" | head -n 1; }
current_java() { java -version 2>&1 | awk -F '"' '/version/ { split($2, v, /\./); if (v[1] == 1) print v[2]; else print v[1]; exit }'; }

# Java : celui que le lanceur trouvera dans le PATH doit correspondre à la version Minecraft.
if [ "${jv:-0}" -gt 0 ] 2>/dev/null; then
  if [ "$(current_java)" != "$jv" ]; then
	echo "@@JAVA $jv"
	jp=$(find_java)
	if [ -z "$jp" ]; then
	  sudo_run /bin/sh -c 'export DEBIAN_FRONTEND=noninteractive; apt-get update -qq && apt-get install -y -qq openjdk-'"$jv"'-jre-headless' >/dev/null 2>&1
	  jp=$(find_java)
	fi
	[ -n "$jp" ] || { echo "@@ERR JAVA $jv"; exit 1; }
	sudo_run update-alternatives --set java "$jp" >/dev/null 2>&1
	[ "$(current_java)" = "$jv" ] || { echo "@@ERR JAVA $jv"; exit 1; }
  fi
fi

downloaded=0
if [ -z "$inst" ]; then
  case "$kind" in
	forge) name="forge-$ver-installer.jar"; url="https://maven.minecraftforge.net/net/minecraftforge/forge/$ver/$name" ;;
	neoforge) name="neoforge-$ver-installer.jar"; url="https://maven.neoforged.net/releases/net/neoforged/neoforge/$ver/$name" ;;
	neoforgelegacy) name="forge-$ver-installer.jar"; url="https://maven.neoforged.net/releases/net/neoforged/forge/$ver/$name" ;;
	*) echo '@@ERR NOKIND'; exit 1 ;;
  esac
  echo "@@DOWNLOAD $name"
  if command -v curl >/dev/null 2>&1; then
	curl -fL --retry 3 --connect-timeout 20 -o "$name.part" "$url"
  else
	wget -q -O "$name.part" "$url"
  fi
  if [ $? -ne 0 ]; then rm -f "$name.part"; echo "@@ERR DOWNLOAD $url"; exit 1; fi
  if [ "$(head -c 2 "$name.part")" != PK ]; then rm -f "$name.part"; echo "@@ERR BADJAR $url"; exit 1; fi
  mv -f "$name.part" "$name"
  inst=$name
  downloaded=1
fi

# L'installateur réécrit user_jvm_args.txt (mémoire du serveur) : on le remet tel qu'il était.
bk=$(mktemp -d)
[ -f user_jvm_args.txt ] && cp -p user_jvm_args.txt "$bk/"
echo '@@INSTALL'
timeout --signal=TERM --kill-after=10s 1500s java -jar "$inst" --installServer </dev/null 2>&1
rc=$?
[ -f "$bk/user_jvm_args.txt" ] && cp -p "$bk/user_jvm_args.txt" user_jvm_args.txt
rm -rf "$bk"
[ "$downloaded" = 1 ] && rm -f "$inst"
rm -f "$inst.log"
[ "$rc" -eq 0 ] || { echo "@@ERR INSTALL $rc"; exit 1; }

[ -f user_jvm_args.txt ] || touch user_jvm_args.txt
( @@PREPARE@@ ) >/dev/null 2>&1 || { echo '@@ERR NOLAUNCHER'; exit 1; }
[ -f eula.txt ] || echo 'eula=true' > eula.txt
left=$(find_missing | head -n 3 | tr '\n' ' ')
if [ -n "$left" ]; then echo "@@ERR MISSING $left"; exit 1; fi
echo '@@DONE'
