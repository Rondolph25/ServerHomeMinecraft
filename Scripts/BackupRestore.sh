#!/bin/bash
set -eu
export LC_ALL=C
umask 077
root="$HOME/.serverhome/schedules/__ID__"
store="$HOME/ServerHomeData/backups/"__NAME__
dir=__DIRECTORY__
session=__SESSION__
real=
safety=
worlds=()
log() { mkdir -p -- "$root"; printf '%s %s\n' "$(date -Is)" "$*" >> "$root/backup.log"; }
fail() { log "ERROR: $*"; echo "$*" >&2; exit 1; }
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
name_ok() { [[ "$1" =~ ^(auto|manual|pre-restore)-[0-9]{8}-[0-9]{6}\.tar\.gz$ ]]; }
# Dossiers de monde de l'archive : dossier de premier niveau contenant level.dat, plus ses variantes _nether et _the_end.
world_names() {
	grep -E '^(\./)?[^/]+/level\.dat$' "$1" | sed -E 's#^(\./)?([^/]+)/level\.dat$#\2#' | sort -u
}
remove_worlds() {
	for w in "${worlds[@]}"; do
		[ -n "$w" ] || continue
		rm -rf -- "$real/$w" "$real/${w}_nether" "$real/${w}_the_end"
	done
}
case "${1:-}" in
list)
	[ -d "$store" ] || exit 0
	find "$store" -maxdepth 1 -type f -name '*.tar.gz' -printf '%T@ %s %f\n' 2>/dev/null | sort -rn | awk '{printf "%d %s %s\n", $1, $2, $3}' | grep -E '^[0-9]+ [0-9]+ (auto|manual|pre-restore)-[0-9]{8}-[0-9]{6}\.tar\.gz$' || true
	;;
restore)
	name=${2:-}
	name_ok "$name" || fail 'Invalid backup name.'
	archive="$store/$name"
	[ -f "$archive" ] && [ ! -L "$archive" ] || fail 'Backup not found.'
	real=$(readlink -f -- "$dir") || fail 'Server directory not found.'
	[ -d "$real" ] || fail 'Server directory not found.'
	command -v tar >/dev/null 2>&1 && command -v gzip >/dev/null 2>&1 || fail 'tar and gzip are required on Ubuntu.'
	mkdir -p -- "$root"
	exec 8>"$root/backup.lock"
	flock -n 8 || fail 'A backup is already running.'
	state=$(server_state)
	[ "$state" = stopped ] || fail 'Stop the server before restoring a backup.'
	tmp=$(mktemp); trap 'rm -f -- "$tmp" "$tmp.v"' EXIT
	tar -tzf "$archive" > "$tmp" 2>/dev/null || fail 'The backup archive is damaged and cannot be restored.'
	[ -s "$tmp" ] || fail 'The backup archive is empty.'
	if grep -q -E '(^|/)\.\.(/|$)|^/' "$tmp"; then fail 'The backup contains unsafe paths; restore refused.'; fi
	tar -tvzf "$archive" > "$tmp.v" 2>/dev/null || fail 'The backup archive is damaged and cannot be restored.'
	if grep -q -E '^[^-dlh]' "$tmp.v"; then fail 'The backup contains special files; restore refused.'; fi
	if grep -E '^[lh]' "$tmp.v" | grep -q -E -- ' -> (/|.*\.\.)| link to (/|.*\.\.)'; then fail 'The backup contains unsafe links; restore refused.'; fi
	need=$(du -sk -- "$real" 2>/dev/null | cut -f1) || need=0
	size=$(stat -c %s -- "$archive")
	avail=$(df -Pk -- "$real" | awk 'NR==2 {print $4}')
	case "${need:-x}:${avail:-x}" in
		*[!0-9:]*) ;;
		*) [ "$avail" -gt "$((need / 2 + size * 3 / 1024))" ] || fail 'Not enough free disk space to restore safely.';;
	esac
	mapfile -t worlds < <(world_names "$tmp")
	for w in "${worlds[@]}"; do
		[[ "$w" =~ ^[A-Za-z0-9._\ -]+$ ]] && [ "$w" != . ] && [ "$w" != .. ] || fail 'The backup contains an unsupported world folder name.'
	done
	mkdir -p -- "$store"
	chmod 700 -- "$store" 2>/dev/null || true
	stamp=$(date +%Y%m%d-%H%M%S)
	safety="pre-restore-$stamp.tar.gz"
	part="$store/.pre-restore-$stamp.partial"
	log "Restore started: $name (safety copy $safety)"
	ex=(--no-wildcards-match-slash --exclude=./logs --exclude=./crash-reports --exclude=./cache --exclude=./.serverhome-control.lock)
	code=0
	tar -C "$real" -czf "$part" "${ex[@]}" . 2>>"$root/backup.log" || code=$?
	if [ "$code" -gt 1 ] || ! tar -tzf "$part" >/dev/null 2>&1; then rm -f -- "$part"; fail 'Could not create the safety copy of the current server; nothing was changed.'; fi
	mv -f -- "$part" "$store/$safety"
	find "$store" -maxdepth 1 -type f -name 'pre-restore-*.tar.gz' -printf '%T@ %p\n' | sort -rn | tail -n +4 | cut -d' ' -f2- | while IFS= read -r old; do rm -f -- "$old"; done
	remove_worlds
	code=0
	tar -xzf "$archive" -C "$real" --no-same-owner --no-overwrite-dir 2>>"$root/backup.log" || code=$?
	if [ "$code" -ne 0 ]; then
		log "ERROR: extraction failed (exit $code); rolling back"
		remove_worlds
		if tar -xzf "$store/$safety" -C "$real" --no-same-owner --no-overwrite-dir 2>>"$root/backup.log"; then
			fail "Restore failed (tar exit $code). The previous state was put back from $safety."
		fi
		fail "Restore failed and the automatic rollback failed. Your data is in $store/$safety."
	fi
	log "Restore finished: $name (${#worlds[@]} world(s) replaced)"
	echo "OK $name $safety ${#worlds[@]}"
	;;
*) echo 'Invalid restore operation.' >&2; exit 1;;
esac
