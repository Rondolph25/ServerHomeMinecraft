#!/bin/bash
set -eu
export LC_ALL=C
umask 077
root="$HOME/.serverhome/schedules/__ID__"
store="$HOME/ServerHomeData/backups/"__NAME__
marker='serverhome-backup-__ID__'
line='* * * * * /bin/bash "$HOME/.serverhome/schedules/__ID__/backup.sh" run # serverhome-backup-__ID__'
dir=__DIRECTORY__
session=__SESSION__
target=__TARGET__
partfile=
saveoff=0
result=
log() { mkdir -p -- "$root"; printf '%s %s\n' "$(date -Is)" "$*" >> "$root/backup.log"; }
fail() { log "ERROR: $*"; echo "$*" >&2; exit 1; }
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
say() { tmux send-keys -t "$target" -l -- "$1" && tmux send-keys -t "$target" Enter; }
cleanup() {
	[ -z "$partfile" ] || rm -f -- "$partfile"
	if [ "$saveoff" = 1 ]; then say save-on || true; fi
}
# managed : session tmux de ServerHome ; external : Java lance hors ServerHome dans ce dossier ; stopped : serveur arrete.
server_state() {
	if command -v tmux >/dev/null 2>&1 && tmux has-session -t "$session" 2>/dev/null; then echo managed; return; fi
	code=0; pids=$(pgrep -x java) || code=$?
	if [ "$code" -eq 0 ]; then
		for pid in $pids; do
			cwd=$(readlink -f -- "/proc/$pid/cwd" 2>/dev/null) || continue
			if [ "$cwd" = "$real" ]; then echo external; return; fi
		done
	fi
	echo stopped
}
# scope 0 : dossier complet ; scope 1 : monde et configuration, sans mods, bibliotheques ni jars.
do_backup() {
	kind=$1; scope=$2
	real=$(readlink -f -- "$dir") || fail 'Server directory not found.'
	[ -d "$real" ] || fail 'Server directory not found.'
	command -v tar >/dev/null 2>&1 && command -v gzip >/dev/null 2>&1 || fail 'tar and gzip are required on Ubuntu.'
	mkdir -p -- "$store"
	chmod 700 -- "$store" 2>/dev/null || true
	need=$(du -sk -- "$real" 2>/dev/null | cut -f1) || need=0
	avail=$(df -Pk -- "$store" | awk 'NR==2 {print $4}')
	case "${need:-x}:${avail:-x}" in
		*[!0-9:]*) ;;
		*) [ "$avail" -gt "$((need / 2))" ] || fail 'Not enough free disk space for the backup.';;
	esac
	state=$(server_state)
	stamp=$(date +%Y%m%d-%H%M%S)
	final="$store/$kind-$stamp.tar.gz"
	partfile="$store/.$kind-$stamp.partial"
	trap cleanup EXIT
	if [ "$state" = managed ]; then
		log 'Pausing world saving and flushing the world to disk'
		say save-off || fail 'Could not pause world saving.'
		saveoff=1
		say 'save-all flush' || true
		sleep 10
	fi
	ex=(--no-wildcards-match-slash --exclude=./logs --exclude=./crash-reports --exclude=./cache --exclude=./.serverhome-control.lock)
	[ "$scope" != 1 ] || ex+=(--exclude=./mods --exclude=./libraries --exclude=./versions '--exclude=./*.jar')
	log "Backup started (kind $kind, server $state, scope $scope)"
	code=0
	tar -C "$real" -czf "$partfile" "${ex[@]}" . 2>>"$root/backup.log" || code=$?
	[ "$code" -le 1 ] || fail "tar failed (exit $code)."
	tar -tzf "$partfile" >/dev/null 2>&1 || fail 'The backup archive could not be verified.'
	mv -f -- "$partfile" "$final"
	partfile=
	if [ "$saveoff" = 1 ]; then
		say save-on || log 'WARNING: could not re-enable world saving; run save-on in the server console'
		saveoff=0
	fi
	size=$(stat -c %s -- "$final")
	log "Backup finished: $(basename -- "$final") ($size bytes)"
	result="$(basename -- "$final") $size $state"
}
prune() {
	keep=$1
	find "$store" -maxdepth 1 -type f -name 'auto-*.tar.gz' -printf '%T@ %p\n' | sort -rn | tail -n +"$((keep + 1))" | cut -d' ' -f2- | while IFS= read -r old; do
		rm -f -- "$old"; log "Old automatic backup removed: $(basename -- "$old")"
	done
}
valid_numbers() {
	case "$1:$2:$3" in *[!0-9:]*|:*|*:|*::*) return 1;; esac
	[ "$1" -ge 10 ] && [ "$1" -le 525600 ] && [ "$2" -ge 1 ] && [ "$2" -le 100 ] && { [ "$3" = 0 ] || [ "$3" = 1 ]; }
}
case "${1:-}" in
status)
	tmp=$(mktemp); err=$(mktemp); trap 'rm -f -- "$tmp" "$err"' EXIT
	read_crontab "$tmp" "$err"; check_crontab "$tmp"
	if grep -F -x -q -- "$line" "$tmp"; then echo ENABLED; else echo DISABLED; fi
	if [ -f "$root/schedule" ]; then cat "$root/schedule"; else echo '0 0 0 7 0'; fi
	if systemctl is-active --quiet cron; then echo CRON_ACTIVE; else echo CRON_INACTIVE; fi
	if [ -d "$store" ]; then
		find "$store" -maxdepth 1 -type f -name '*.tar.gz' -printf '%s\n' 2>/dev/null | awk '{n++; s+=$1} END {print n+0, s+0}'
		find "$store" -maxdepth 1 -type f -name '*.tar.gz' -printf '%T@ %s %f\n' 2>/dev/null | sort -rn | head -n 12 | awk '{printf "%d %s %s\n", $1, $2, $3}'
	else
		echo '0 0'
	fi
	echo '---'
	if [ -f "$root/backup.log" ]; then tail -n 6 -- "$root/backup.log"; fi
	;;
now)
	scope=${2:-0}
	case "$scope" in 0|1) ;; *) echo 'Invalid backup scope.' >&2; exit 1;; esac
	mkdir -p -- "$root"
	exec 8>"$root/backup.lock"
	flock -n 8 || fail 'A backup is already running.'
	do_backup manual "$scope"
	echo "OK $result"
	;;
enable|disable)
	action=$1; interval=${2:-}; keep=${3:-}; scope=${4:-}; source64=${5:-}
	valid_numbers "$interval" "$keep" "$scope" || { echo 'Invalid backup settings.' >&2; exit 1; }
	mkdir -p -- "$root"
	exec 8>"$root/backup.lock"
	flock -w 5 8 || { echo 'A backup is in progress. Try again after it completes.' >&2; exit 1; }
	tmp=$(mktemp); err=$(mktemp); nextcron=$(mktemp)
	trap 'rm -f -- "$tmp" "$err" "$nextcron" "$root/backup.sh.new" "$root/schedule.new"' EXIT
	read_crontab "$tmp" "$err"; check_crontab "$tmp"
	grep -F -x -v -- "$line" "$tmp" > "$nextcron" || [ "$?" -eq 1 ]
	next=$(( $(date +%s) + interval * 60 ))
	if [ "$action" = enable ]; then
		command -v tar >/dev/null 2>&1 && command -v gzip >/dev/null 2>&1 || { echo 'tar and gzip are required on Ubuntu.' >&2; exit 1; }
		if ! systemctl is-active --quiet cron; then echo 'The Ubuntu cron service is not active.' >&2; exit 1; fi
		printf %s "$source64" | base64 -d > "$root/backup.sh.new"
		bash -n "$root/backup.sh.new"
		mv -f -- "$root/backup.sh.new" "$root/backup.sh"
		printf '%s\n' "$line" >> "$nextcron"
		printf '%s %s 1 %s %s\n' "$interval" "$next" "$keep" "$scope" > "$root/schedule.new"
		crontab "$nextcron"
		mv -f -- "$root/schedule.new" "$root/schedule"
	else
		printf '%s %s 0 %s %s\n' "$interval" "$next" "$keep" "$scope" > "$root/schedule.new"
		mv -f -- "$root/schedule.new" "$root/schedule"
		crontab "$nextcron"
	fi
	;;
run)
	[ -d "$root" ] || exit 1
	exec 8>"$root/backup.lock"
	flock -n 8 || exit 0
	exec >/dev/null 2>&1
	[ -f "$root/schedule" ] || { log 'ERROR: schedule missing'; exit 1; }
	read -r interval next active keep scope < "$root/schedule" || { log 'ERROR: invalid schedule'; exit 1; }
	case "$next:$active" in *[!0-9:]*|:*|*:) log 'ERROR: invalid schedule'; exit 1;; esac
	valid_numbers "$interval" "$keep" "$scope" || { log 'ERROR: invalid schedule values'; exit 1; }
	[ "$active" = 1 ] || exit 0
	now=$(date +%s)
	[ "$now" -ge "$next" ] || exit 0
	if [ -f "$root/backup.log" ] && [ "$(stat -c %s -- "$root/backup.log")" -gt 200000 ]; then
		tail -n 200 -- "$root/backup.log" > "$root/backup.log.new" && mv -f -- "$root/backup.log.new" "$root/backup.log"
	fi
	printf '%s %s 1 %s %s\n' "$interval" "$((now + interval * 60))" "$keep" "$scope" > "$root/schedule.new"
	mv -f -- "$root/schedule.new" "$root/schedule"
	do_backup auto "$scope"
	prune "$keep"
	;;
*) echo 'Invalid backup operation.' >&2; exit 1;;
esac
