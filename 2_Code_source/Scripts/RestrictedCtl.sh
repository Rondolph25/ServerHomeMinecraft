#!/bin/bash
# Pilotage des serveurs du propriétaire pour un compte Linux restreint ServerHome.
# Lancé par sudo sous l'identité du propriétaire (voir RestrictedSetup.sh) : console, démarrage et arrêt uniquement.
# Les noms de serveur et les commandes arrivent en hexadécimal : rien n'est jamais interprété par un shell.
set -u
export LC_ALL=C
umask 077

owner=$(id -un)
home=$(getent passwd "$owner" | cut -d: -f6)
base="$home/VosServeurs"

die() { echo "$*" >&2; exit 1; }

# Hexadécimal -> texte (octets UTF-8), refuse ce qui n'est pas de l'hexadécimal pair et de taille raisonnable.
decode_hex() {
  case "$1" in ''|*[!0-9a-fA-F]*) return 1;; esac
  [ $(( ${#1} % 2 )) -eq 0 ] || return 1
  [ "${#1}" -le 4096 ] || return 1
  printf '%b' "$(printf '%s' "$1" | sed 's/../\\x&/g')"
}

dir=""
session=""

select_server() {
  local name
  name=$(decode_hex "${1:-}") || die "Invalid server name."
  case "$name" in ''|.|..|.*|*/*|*[[:cntrl:]]*) die "Invalid server name.";; esac
  [ -d "$base/$name" ] && [ ! -L "$base/$name" ] || die "Server not found."
  dir=$(readlink -f -- "$base/$name") || die "Server not found."
  # Même nom de session tmux que l'application Windows (chemin « /home/<utilisateur>/VosServeurs/<nom> »).
  session="serverhome_$(printf '%s' "/home/$owner/VosServeurs/$name" | sha256sum | cut -d' ' -f1)"
}

require_tmux() { command -v tmux >/dev/null 2>&1 || die "tmux is required on Ubuntu (sudo apt install tmux)."; }

has_session() { tmux has-session -t "=$session" 2>/dev/null; }

is_external() {
  local pids pid cwd code
  pids=$(pgrep -x java); code=$?
  if [ "$code" -ne 0 ] && [ "$code" -ne 1 ]; then die "Cannot inspect Java processes."; fi
  for pid in $pids; do
	cwd=$(readlink -f -- "/proc/$pid/cwd" 2>/dev/null) || { [ ! -d "/proc/$pid" ] && continue; die "Cannot inspect a Java process."; }
	[ "$cwd" = "$dir" ] && return 0
  done
  return 1
}

cmd_ping() { echo "SERVERHOME_CTL 1 $owner"; }

cmd_list() {
  local entry name
  for entry in "$base"/*/; do
	name=${entry%/}
	[ -d "$name" ] && [ ! -L "$name" ] || continue
	printf '%s' "${name##*/}" | od -An -v -tx1 | tr -d ' \n'
	printf '\n'
  done
}

cmd_status() {
  select_server "${1:-}"
  require_tmux
  if has_session; then echo MANAGED; elif is_external; then echo EXTERNAL; else echo STOPPED; fi
}

cmd_start() {
  select_server "${1:-}"
  require_tmux
  command -v flock >/dev/null 2>&1 || die "flock is required."
  exec 9>"$dir/.serverhome-control.lock" || exit 1
  flock -w 10 9 || die "Another server operation is in progress."
  if has_session; then echo MANAGED; return 0; fi
  if is_external; then echo EXTERNAL; return 0; fi
  local script launch cpus
  if [ -f "$dir/start.sh" ]; then script=./start.sh; elif [ -f "$dir/run.sh" ]; then script=./run.sh; else die "Neither start.sh nor run.sh was found."; fi
  launch="bash $script"
  if [ -s "$dir/.serverhome-cpus" ] && command -v taskset >/dev/null 2>&1; then
	cpus=$(head -n 1 "$dir/.serverhome-cpus" | tr -d ' \r')
	case "$cpus" in ''|*[!0-9,-]*) ;; *) taskset -c "$cpus" true 2>/dev/null && launch="taskset -c $cpus bash $script";; esac
  fi
  tmux new-session -d -s "$session" -c "$dir" "$launch" 9>&- || exit 1
  echo STARTED
}

send_line() {
  tmux send-keys -t "=$session:0.0" -l -- "$1" && tmux send-keys -t "=$session:0.0" Enter
}

cmd_stop() {
  select_server "${1:-}"
  require_tmux
  has_session || { echo NO_SESSION; return 0; }
  send_line stop || exit 1
  echo SENT
}

cmd_send() {
  local text
  select_server "${1:-}"
  text=$(decode_hex "${2:-}") || die "Invalid command."
  case "$text" in ''|/*|*[[:cntrl:]]*) die "Enter one console command without a leading slash or control characters.";; esac
  [ "${#text}" -le 2048 ] || die "Command too long."
  require_tmux
  has_session || { echo NO_SESSION; return 0; }
  send_line "$text" || exit 1
  echo SENT
}

cmd_capture() {
  local output
  select_server "${1:-}"
  require_tmux
  has_session || { echo SESSION_GONE; return 0; }
  output=$(tmux capture-pane -p -t "=$session:0.0" -S -500) || { has_session || { echo SESSION_GONE; return 0; }; exit 1; }
  printf 'CAPTURED\n%s' "$output"
}

case "${1:-}" in
  ping) cmd_ping ;;
  list) cmd_list ;;
  status) cmd_status "${2:-}" ;;
  start) cmd_start "${2:-}" ;;
  stop) cmd_stop "${2:-}" ;;
  send) cmd_send "${2:-}" "${3:-}" ;;
  capture) cmd_capture "${2:-}" ;;
  *) die "Unknown command." ;;
esac
