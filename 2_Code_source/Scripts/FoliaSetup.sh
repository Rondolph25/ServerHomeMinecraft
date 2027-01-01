#!/bin/bash
# ServerHome - aide Folia : inspect | swap | revert | tune. La sortie est lue par FoliaSetup.cs.
set -u
cmd=${1:-}
dir=${2:-}
if [ -z "$dir" ] || [ ! -d "$dir" ] || [ -L "$dir" ]; then echo "Dossier du serveur invalide." >&2; exit 2; fi
cd -- "$dir" || exit 2
running() { pgrep -f '[j]ava' >/dev/null 2>&1; }

# Lit les réglages de threads dans config/paper-global.yml (sections threaded-regions et chunk-system).
current() {
  awk '
	/^[^ #\t]/ { sec = $1 }
	sec == "threaded-regions:" && $1 == "threads:" { print "TICK " $2 }
	sec == "chunk-system:" && $1 == "io-threads:" { print "IO " $2 }
	sec == "chunk-system:" && $1 == "worker-threads:" { print "WORKERS " $2 }
  ' config/paper-global.yml
}

case "$cmd" in
inspect)
  echo "CORES $(nproc 2>/dev/null || echo 1)"
  echo "MEM $(awk '/MemTotal/ { print int($2 / 1024) }' /proc/meminfo 2>/dev/null || echo 0)"
  echo "JAVA $(java -version 2>&1 | head -n1)"
  if running; then echo "RUNNING 1"; else echo "RUNNING 0"; fi
  if [ -f server.jar ] && [ ! -L server.jar ]; then echo "JAR 1"; else echo "JAR 0"; fi
  if [ -f server.jar ] && command -v unzip >/dev/null 2>&1; then
	v=$(unzip -p server.jar version.json 2>/dev/null | head -c 4096 | grep -ao '"id"[[:space:]]*:[[:space:]]*"[0-9][0-9.]*"' | head -n1 | grep -o '[0-9][0-9.]*')
	echo "VERSION ${v:-}"
  fi
  if [ -f logs/latest.log ]; then
	s=$(grep -aoE 'This server is running [A-Za-z]+' logs/latest.log | tail -n1 | awk '{ print $NF }')
	echo "SOFTWARE ${s:-}"
	lv=$(grep -aoE 'Starting minecraft server version [0-9.]+' logs/latest.log | tail -n1 | awk '{ print $NF }')
	echo "LOGVERSION ${lv:-}"
  fi
  mods=0
  if [ -d mods ]; then mods=$(find mods -maxdepth 1 -name '*.jar' | wc -l); fi
  echo "MODS $mods"
  loaders=0
  for d in libraries/net/minecraftforge libraries/net/neoforged libraries/net/fabricmc; do [ -d "$d" ] && loaders=1; done
  echo "LOADERS $loaders"
  echo "LAUNCHER $(grep -l -e '-jar server.jar' start.sh run.sh 2>/dev/null | head -n1)"
  if [ -f config/paper-global.yml ]; then echo "CONFIG 1"; current; else echo "CONFIG 0"; fi
  echo "PREVIOUS $(ls -1 server.jar.before-folia-* 2>/dev/null | wc -l)"
  if [ -d plugins ]; then
	for j in plugins/*.jar; do
	  [ -f "$j" ] || continue
	  if command -v unzip >/dev/null 2>&1; then
		if unzip -p "$j" plugin.yml paper-plugin.yml 2>/dev/null | grep -aiqE "^folia-supported:[[:space:]]*[\"']?true"; then st=1; else st=0; fi
	  else
		st=2
	  fi
	  echo "PLUGIN $st $(basename "$j")"
	done
  fi
  ;;
swap)
  stage=${3:-}
  case "$stage" in ''|*[!A-Za-z0-9._-]*) echo "Nom de fichier temporaire invalide." >&2; exit 2 ;; esac
  if running; then echo "Un processus Java fonctionne : arrêtez le serveur." >&2; exit 3; fi
  if [ ! -f server.jar ] || [ -L server.jar ]; then echo "server.jar est absent ou n'est pas un fichier ordinaire." >&2; exit 4; fi
  if [ ! -f "$stage" ] || [ -L "$stage" ]; then echo "Le fichier Folia envoyé est introuvable." >&2; exit 5; fi
  keep="server.jar.before-folia-$(date +%Y%m%d-%H%M%S)"
  chmod --reference=server.jar -- "$stage" || exit 6
  if ! mv -- server.jar "$keep"; then exit 7; fi
  if ! mv -f -- "$stage" server.jar; then mv -- "$keep" server.jar; exit 7; fi
  echo "OK $keep"
  ;;
revert)
  if running; then echo "Un processus Java fonctionne : arrêtez le serveur." >&2; exit 3; fi
  last=$(ls -1t server.jar.before-folia-* 2>/dev/null | head -n1)
  if [ -z "$last" ] || [ ! -f "$last" ] || [ -L "$last" ]; then echo "Aucun jar précédent à restaurer." >&2; exit 4; fi
  if [ -f server.jar ] && [ ! -L server.jar ]; then mv -f -- server.jar server.jar.folia || exit 7; fi
  if ! mv -- "$last" server.jar; then [ -f server.jar.folia ] && mv -- server.jar.folia server.jar; exit 7; fi
  echo "OK $last"
  ;;
tune)
  tick=${3:-}; io=${4:-}; workers=${5:-}
  for n in "$tick" "$io" "$workers"; do
	case "$n" in ''|*[!0-9]*) echo "Valeur de threads invalide." >&2; exit 2 ;; esac
	if [ "$n" -lt 1 ] || [ "$n" -gt 256 ]; then echo "Valeur de threads invalide." >&2; exit 2; fi
  done
  if [ ! -f config/paper-global.yml ] || [ -L config/paper-global.yml ]; then echo "NOCONFIG"; exit 0; fi
  tmp=$(mktemp config/paper-global.yml.XXXXXX) || exit 6
  awk -v t="$tick" -v i="$io" -v w="$workers" '
	/^[^ #\t]/ { sec = $1 }
	sec == "threaded-regions:" && $1 == "threads:" { sub(/threads:.*/, "threads: " t) }
	sec == "chunk-system:" && $1 == "io-threads:" { sub(/io-threads:.*/, "io-threads: " i) }
	sec == "chunk-system:" && $1 == "worker-threads:" { sub(/worker-threads:.*/, "worker-threads: " w) }
	{ print }
  ' config/paper-global.yml > "$tmp" || { rm -f -- "$tmp"; exit 6; }
  cp -p -- config/paper-global.yml config/paper-global.yml.serverhome-bak
  chmod --reference=config/paper-global.yml -- "$tmp"
  mv -f -- "$tmp" config/paper-global.yml || exit 7
  echo "OK"
  current
  ;;
*)
  echo "Commande inconnue." >&2
  exit 2
  ;;
esac
