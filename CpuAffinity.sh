#!/bin/bash
# Répartition des serveurs Minecraft sur les cœurs du processeur (taskset).
# scan : détecte les cœurs, la RAM et les serveurs de ~/VosServeurs.
# apply <0|1> <plan en base64> : écrit <serveur>/.serverhome-cpus (lu au démarrage) et, si 1, l'applique aux serveurs déjà lancés.
set -u
root="$HOME/VosServeurs"

xmx_of() {
	local dir=$1 f m v u
	for f in user_jvm_args.txt variables.txt start.sh run.sh; do
		[ -f "$dir/$f" ] || continue
		m=$(grep -o -E -- '-Xmx[0-9]+[MmGg]' "$dir/$f" 2>/dev/null | head -n 1)
		[ -n "$m" ] || continue
		v=${m#-Xmx}; u=${v: -1}; v=${v%?}
		case "$u" in [Gg]) echo $((v * 1024));; *) echo "$v";; esac
		return
	done
	echo 0
}

java_pids() {
	local pid cwd code=0 pids out=
	pids=$(pgrep -x java) || code=$?
	[ "$code" -le 1 ] || return 1
	for pid in $pids; do
		cwd=$(readlink -f -- "/proc/$pid/cwd" 2>/dev/null) || continue
		[ "$cwd" = "$1" ] && out="$out $pid"
	done
	echo "$out"
}

valid_list() {
	case "$1" in ''|*[!0-9,-]*|,*|-*|*,|*-) return 1;; esac
	taskset -c "$1" true 2>/dev/null
}

case "${1:-}" in
scan)
	online=$(cat /sys/devices/system/cpu/online 2>/dev/null)
	case "$online" in ''|*[!0-9,-]*) online="0-$(( $(getconf _NPROCESSORS_ONLN) - 1 ))";; esac
	model=$(grep -m1 'model name' /proc/cpuinfo 2>/dev/null | cut -d: -f2- | tr -d '\r\n' | sed 's/^ *//')
	printf 'CPUS %s\n' "$online"
	printf 'MODEL %s\n' "$(printf %s "$model" | base64 -w0)"
	awk '/^MemTotal:/{t=$2} /^MemAvailable:/{a=$2} END{printf "MEM %d %d\n", t/1024, a/1024}' /proc/meminfo
	if command -v taskset >/dev/null 2>&1; then echo 'TASKSET 1'; else echo 'TASKSET 0'; fi
	for d in "$root"/*/; do
		[ -d "$d" ] && [ ! -L "${d%/}" ] || continue
		name=$(basename -- "$d")
		case "$name" in *[[:cntrl:]]*) continue;; esac
		[ -f "$d/start.sh" ] || [ -f "$d/run.sh" ] || continue
		dir=$(readlink -f -- "$d") || continue
		pids=$(java_pids "$dir") || pids=
		running=0; live=-
		for pid in $pids; do
			running=1
			live=$(taskset -cp "$pid" 2>/dev/null | sed 's/.*: //' | tr -d ' \r\n')
			[ -n "$live" ] || live=-
			break
		done
		saved=-
		if [ -s "$dir/.serverhome-cpus" ]; then
			saved=$(head -n 1 "$dir/.serverhome-cpus" | tr -d ' \r\n')
			case "$saved" in ''|*[!0-9,-]*) saved=-;; esac
		fi
		printf 'SRV %s %s %s %s %s\n' "$(printf %s "$name" | base64 -w0)" "$running" "$(xmx_of "$dir")" "$saved" "$live"
	done
	;;
apply)
	live=${2:-0}
	command -v taskset >/dev/null 2>&1 || { echo 'taskset is required (package util-linux).' >&2; exit 1; }
	plan=$(printf %s "${3:-}" | base64 -d 2>/dev/null) || { echo 'Invalid plan.' >&2; exit 1; }
	realroot=$(readlink -f -- "$root") || { echo 'VosServeurs folder not found.' >&2; exit 1; }
	while IFS=' ' read -r enc list; do
		[ -n "$enc" ] || continue
		name=$(printf %s "$enc" | base64 -d 2>/dev/null) || { echo "ERR $enc bad-name"; continue; }
		case "$name" in ''|.|..|*/*|*[[:cntrl:]]*) echo "ERR $enc bad-name"; continue;; esac
		dir=$(readlink -f -- "$root/$name" 2>/dev/null) || { echo "ERR $enc missing"; continue; }
		[ -d "$dir" ] && [ "$(dirname -- "$dir")" = "$realroot" ] || { echo "ERR $enc missing"; continue; }
		if [ "$list" = - ]; then
			rm -f -- "$dir/.serverhome-cpus" || { echo "ERR $enc write"; continue; }
			target=$(cat /sys/devices/system/cpu/online 2>/dev/null)
		else
			valid_list "$list" || { echo "ERR $enc invalid-cpus"; continue; }
			printf '%s\n' "$list" > "$dir/.serverhome-cpus.new" && mv -f -- "$dir/.serverhome-cpus.new" "$dir/.serverhome-cpus" || { rm -f -- "$dir/.serverhome-cpus.new"; echo "ERR $enc write"; continue; }
			target=$list
		fi
		applied=0
		if [ "$live" = 1 ] && [ -n "$target" ]; then
			for pid in $(java_pids "$dir"); do
				taskset -a -c -p "$target" "$pid" >/dev/null 2>&1 </dev/null && applied=$((applied + 1))
			done
		fi
		echo "OK $enc $applied"
	done <<< "$plan"
	;;
*) echo 'Invalid operation.' >&2; exit 1;;
esac
