#!/bin/bash
set -eu
export LC_ALL=C
umask 077
root="$HOME/.serverhome/schedules/__ID__"
marker='serverhome-restart-__ID__'
line='* * * * * /bin/bash "$HOME/.serverhome/schedules/__ID__/restart.sh" run # serverhome-restart-__ID__'
dir=__DIRECTORY__
session=__SESSION__
target=__TARGET__
log() { printf '%s %s\n' "$(date -Is)" "$*"; }
read_crontab() {
	if crontab -l > "$1" 2> "$2"; then return; fi
	if grep -q '^no crontab for ' "$2"; then : > "$1"; return; fi
	cat "$2" >&2; return 1
}
check_crontab() {
	count=$(grep -F -c -- "$marker" "$1" || true)
	exact=$(grep -F -x -c -- "$line" "$1" || true)
	if [ "$count" -gt 1 ] || [ "$count" != "$exact" ]; then
		echo 'The ServerHome cron entry was modified; refusing to overwrite it.' >&2; exit 1
	fi
}
case "${1:-}" in
read)
	tmp=$(mktemp); err=$(mktemp); trap 'rm -f -- "$tmp" "$err"' EXIT
	read_crontab "$tmp" "$err"; check_crontab "$tmp"
	if grep -F -x -q -- "$line" "$tmp"; then echo ENABLED; else echo DISABLED; fi
	if [ -f "$root/schedule" ]; then cat "$root/schedule"; else echo '0 0 0'; fi
	if systemctl is-active --quiet cron; then echo CRON_ACTIVE; else echo CRON_INACTIVE; fi
	if [ -f "$root/restart.log" ]; then tail -n 4 -- "$root/restart.log"; fi
	;;
enable|disable)
	action=$1; interval=$2; source64=$3
	case "$interval" in ''|*[!0-9]*) echo 'Invalid interval.' >&2; exit 1;; esac
	[ "$interval" -ge 1 ] && [ "$interval" -le 525600 ] || { echo 'Invalid interval.' >&2; exit 1; }
	mkdir -p -- "$root"
	exec 8>"$root/schedule.lock"
	flock -w 5 8 || { echo 'A scheduled restart is in progress. Try again after it completes.' >&2; exit 1; }
	tmp=$(mktemp); err=$(mktemp); nextcron=$(mktemp)
	trap 'rm -f -- "$tmp" "$err" "$nextcron" "$root/restart.sh.new" "$root/schedule.new"' EXIT
	read_crontab "$tmp" "$err"; check_crontab "$tmp"
	grep -F -x -v -- "$line" "$tmp" > "$nextcron" || [ "$?" -eq 1 ]
	next=$(( $(date +%s) + interval * 60 ))
	if [ "$action" = enable ]; then
		command -v tmux >/dev/null || { echo 'tmux is required.' >&2; exit 1; }
		if ! systemctl is-active --quiet cron; then echo 'The Ubuntu cron service is not active.' >&2; exit 1; fi
		printf %s "$source64" | base64 -d > "$root/restart.sh.new"
		bash -n "$root/restart.sh.new"
		mv -f -- "$root/restart.sh.new" "$root/restart.sh"
		printf '%s\n' "$line" >> "$nextcron"
		printf '%s %s 1\n' "$interval" "$next" > "$root/schedule.new"
		crontab "$nextcron"
		mv -f -- "$root/schedule.new" "$root/schedule"
	else
		printf '%s %s 0\n' "$interval" "$next" > "$root/schedule.new"
		mv -f -- "$root/schedule.new" "$root/schedule"
		crontab "$nextcron"
	fi
	;;
run)
	[ -d "$root" ] || exit 1
	exec 8>"$root/schedule.lock"
	flock -n 8 || exit 0
	exec >>"$root/restart.log" 2>&1
	[ -f "$root/schedule" ] || { log 'ERROR: schedule missing'; exit 1; }
	read -r interval next active < "$root/schedule" || { log 'ERROR: invalid schedule'; exit 1; }
	case "$interval:$next:$active" in *[!0-9:]*|:*|*:) log 'ERROR: invalid schedule'; exit 1;; esac
	[ "$active" = 1 ] || exit 0
	[ "$interval" -ge 1 ] && [ "$interval" -le 525600 ] || { log 'ERROR: invalid interval'; exit 1; }
	now=$(date +%s)
	[ "$now" -ge "$next" ] || exit 0
	printf '%s %s 1\n' "$interval" "$((now + interval * 60))" > "$root/schedule.new"
	mv -f -- "$root/schedule.new" "$root/schedule"
	dir=$(readlink -f -- "$dir") || { log 'ERROR: server directory missing'; exit 1; }
	[ -d "$dir" ] || { log 'ERROR: server directory missing'; exit 1; }
	command -v tmux >/dev/null || { log 'ERROR: tmux missing'; exit 1; }
	exec 9>"$dir/.serverhome-control.lock"
	flock -w 10 9 || { log 'ERROR: another server operation is in progress'; exit 1; }
	if ! tmux has-session -t "$session" 2>/dev/null; then log 'SKIPPED: no managed session; server was not started'; exit 0; fi
	tty=$(tmux display-message -p -t "$target" '#{pane_tty}') || { log 'ERROR: cannot identify server terminal'; exit 1; }
	case "$tty" in /dev/pts/[0-9]*) ;; *) log 'ERROR: unexpected terminal'; exit 1;; esac
	code=0; pids=$(pgrep -u "$(id -u)" -t "${tty#/dev/}" -x java) || code=$?
	[ "$code" -ne 1 ] || { log 'SKIPPED: no Java process in the managed terminal'; exit 0; }
	[ "$code" -eq 0 ] || { log 'ERROR: cannot inspect Java processes'; exit 1; }
	found=0
	for pid in $pids; do
		cwd=$(readlink -f -- "/proc/$pid/cwd" 2>/dev/null) || { log 'ERROR: cannot inspect Java process'; exit 1; }
		[ "$cwd" != "$dir" ] || found=1
	done
	[ "$found" -eq 1 ] || { log 'SKIPPED: managed Java process is not in this server directory'; exit 0; }
	log 'Sending stop to managed server'
	tmux send-keys -t "$target" -l -- stop && tmux send-keys -t "$target" Enter || { log 'ERROR: stop could not be sent; no restart attempted'; exit 1; }
	for attempt in $(seq 1 150); do
		if ! tmux has-session -t "$session" 2>/dev/null; then
			code=0; pids=$(pgrep -x java) || code=$?
			[ "$code" -eq 0 ] || [ "$code" -eq 1 ] || { log 'ERROR: cannot inspect Java processes'; exit 1; }
			for pid in $pids; do
				cwd=$(readlink -f -- "/proc/$pid/cwd" 2>/dev/null) || { [ ! -d "/proc/$pid" ] && continue; log 'ERROR: cannot inspect Java process'; exit 1; }
				[ "$cwd" != "$dir" ] || { log 'ERROR: Java still uses this server directory; no restart attempted'; exit 1; }
			done
			if [ -f "$dir/start.sh" ]; then script=./start.sh; elif [ -f "$dir/run.sh" ]; then script=./run.sh; else log 'ERROR: launch script missing'; exit 1; fi
			launch="bash $script"
			if [ -s "$dir/.serverhome-cpus" ] && command -v taskset >/dev/null 2>&1; then
				cpus=$(head -n 1 "$dir/.serverhome-cpus" | tr -d ' \r')
				case "$cpus" in ''|*[!0-9,-]*) ;; *) taskset -c "$cpus" true 2>/dev/null && launch="taskset -c $cpus bash $script";; esac
			fi
			tmux new-session -d -s __SESSION_NAME__ -c "$dir" "$launch" 9>&- 8>&- || { log 'ERROR: could not start session'; exit 1; }
			log 'Start requested; check the server log for successful startup'
			exit 0
		fi
		sleep 2
	done
	log 'ERROR: server did not stop within 5 minutes; no restart attempted'
	exit 1
	;;
*) echo 'Invalid scheduler operation.' >&2; exit 1;;
esac
