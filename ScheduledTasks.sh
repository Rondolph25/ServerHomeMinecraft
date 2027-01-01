#!/bin/bash
set -eu
export LC_ALL=C
umask 077
root="$HOME/.serverhome/schedules/__ID__"
marker='serverhome-tasks-__ID__'
line='* * * * * /bin/bash "$HOME/.serverhome/schedules/__ID__/tasks.sh" run # serverhome-tasks-__ID__'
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
# Une ligne de tache : actif|HHMM|jours(1=lundi..7=dimanche)|action|avertissements en minutes|commande en base64
# Une ligne de message : MSG|restart ou stop|texte en base64, {m} est remplace par les minutes restantes.
# Texte sur une seule ligne, sans caractere de controle (les octets non ASCII sont acceptes).
plain_text() { [ -n "$1" ] && [ "${#1}" -le "$2" ] && [[ "$1" != *[[:cntrl:]]* ]]; }
valid_tasks() {
	n=0
	while IFS= read -r row || [ -n "$row" ]; do
		n=$((n + 1))
		[ "$n" -le 30 ] || return 1
		if [[ "$row" =~ ^MSG\|(restart|stop)\|([A-Za-z0-9+/=]+)$ ]] && [ "${#BASH_REMATCH[2]}" -ge 4 ] && [ "${#BASH_REMATCH[2]}" -le 400 ]; then
			text=$(printf %s "${BASH_REMATCH[2]}" | base64 -d 2>/dev/null) || return 1
			plain_text "$text" 200 || return 1
			continue
		fi
		[[ "$row" =~ ^[01]\|([01][0-9]|2[0-3])[0-5][0-9]\|[1-7]{1,7}\|(restart|start|stop|command)\|([0-9]{1,3}(,[0-9]{1,3}){0,4})?\|([A-Za-z0-9+/=]*)$ ]] && [ "${#row}" -le 440 ] || return 1
		IFS='|' read -r _on _time _days action warn payload <<< "$row"
		for w in ${warn//,/ }; do [ "$w" -ge 1 ] && [ "$w" -le 120 ] || return 1; done
		case "$action" in
			restart|stop) [ -z "$payload" ] || return 1;;
			start) [ -z "$payload" ] && [ -z "$warn" ] || return 1;;
			command)
				[ -z "$warn" ] && [ -n "$payload" ] || return 1
				text=$(printf %s "$payload" | base64 -d 2>/dev/null) || return 1
				plain_text "$text" 400 || return 1;;
		esac
	done < "$1"
}
managed() { tmux has-session -t "$session" 2>/dev/null; }
say() { tmux send-keys -t "$target" -l -- "$1" && tmux send-keys -t "$target" Enter; }
java_in_dir() {
	code=0; pids=$(pgrep -x java) || code=$?
	[ "$code" -eq 0 ] || [ "$code" -eq 1 ] || { log 'ERROR: cannot inspect Java processes'; return 2; }
	for pid in $pids; do
		cwd=$(readlink -f -- "/proc/$pid/cwd" 2>/dev/null) || continue
		[ "$cwd" != "$dir" ] || return 0
	done
	return 1
}
stop_server() {
	if ! managed; then log 'SKIPPED: no managed session'; return 1; fi
	log 'Sending stop to managed server'
	say stop || { log 'ERROR: stop could not be sent'; return 1; }
	for attempt in $(seq 1 150); do
		if ! managed; then
			code=0; java_in_dir || code=$?
			[ "$code" -eq 1 ] || { log 'ERROR: Java still uses this server directory'; return 1; }
			return 0
		fi
		sleep 2
	done
	log 'ERROR: server did not stop within 5 minutes'
	return 1
}
start_server() {
	if managed; then log 'SKIPPED: server already running'; return 1; fi
	code=0; java_in_dir || code=$?
	[ "$code" -eq 1 ] || { log 'SKIPPED: a Java process already uses this server directory'; return 1; }
	if [ -f "$dir/start.sh" ]; then script=./start.sh; elif [ -f "$dir/run.sh" ]; then script=./run.sh; else log 'ERROR: launch script missing'; return 1; fi
	launch="bash $script"
	if [ -s "$dir/.serverhome-cpus" ] && command -v taskset >/dev/null 2>&1; then
		cpus=$(head -n 1 "$dir/.serverhome-cpus" | tr -d ' \r')
		case "$cpus" in ''|*[!0-9,-]*) ;; *) taskset -c "$cpus" true 2>/dev/null && launch="taskset -c $cpus bash $script";; esac
	fi
	tmux new-session -d -s __SESSION_NAME__ -c "$dir" "$launch" 9>&- 8>&- || { log 'ERROR: could not start session'; return 1; }
	log 'Start requested; check the server log for successful startup'
}
message_for() {
	m=$(grep -F -m1 -- "MSG|$1|" "$root/tasks" | cut -d'|' -f3) || m=
	if [ -n "$m" ]; then text=$(printf %s "$m" | base64 -d 2>/dev/null) || text=; else text=; fi
	[ -n "$text" ] || text="Server $1 in {m} minute(s)."
	printf '%s' "${text//\{m\}/$2}"
}
case "${1:-}" in
read)
	tmp=$(mktemp); err=$(mktemp); trap 'rm -f -- "$tmp" "$err"' EXIT
	read_crontab "$tmp" "$err"; check_crontab "$tmp"
	if grep -F -x -q -- "$line" "$tmp"; then echo ENABLED; else echo DISABLED; fi
	if systemctl is-active --quiet cron; then echo CRON_ACTIVE; else echo CRON_INACTIVE; fi
	echo '---'
	if [ -f "$root/tasks" ]; then cat "$root/tasks"; fi
	echo '---'
	if [ -f "$root/tasks.log" ]; then tail -n 8 -- "$root/tasks.log"; fi
	;;
write)
	enabled=${2:-}; source64=${3:-}; tasks64=${4:-}
	[ "$enabled" = 0 ] || [ "$enabled" = 1 ] || { echo 'Invalid scheduler settings.' >&2; exit 1; }
	mkdir -p -- "$root"
	exec 8>"$root/tasks.lock"
	flock -w 5 8 || { echo 'A scheduled task is in progress. Try again after it completes.' >&2; exit 1; }
	tmp=$(mktemp); err=$(mktemp); nextcron=$(mktemp)
	trap 'rm -f -- "$tmp" "$err" "$nextcron" "$root/tasks.sh.new" "$root/tasks.new"' EXIT
	printf %s "$tasks64" | base64 -d > "$root/tasks.new" 2>/dev/null || { echo 'Invalid task list.' >&2; exit 1; }
	valid_tasks "$root/tasks.new" || { echo 'The task list is invalid; nothing was changed.' >&2; exit 1; }
	read_crontab "$tmp" "$err"; check_crontab "$tmp"
	grep -F -x -v -- "$line" "$tmp" > "$nextcron" || [ "$?" -eq 1 ]
	if [ "$enabled" = 1 ]; then
		command -v tmux >/dev/null || { echo 'tmux is required.' >&2; exit 1; }
		if ! systemctl is-active --quiet cron; then echo 'The Ubuntu cron service is not active.' >&2; exit 1; fi
		printf %s "$source64" | base64 -d > "$root/tasks.sh.new"
		bash -n "$root/tasks.sh.new"
		mv -f -- "$root/tasks.sh.new" "$root/tasks.sh"
		printf '%s\n' "$line" >> "$nextcron"
		mv -f -- "$root/tasks.new" "$root/tasks"
		crontab "$nextcron"
	else
		mv -f -- "$root/tasks.new" "$root/tasks"
		crontab "$nextcron"
	fi
	;;
run)
	[ -d "$root" ] || exit 1
	exec 8>"$root/tasks.lock"
	flock -n 8 || exit 0
	exec >>"$root/tasks.log" 2>&1
	[ -f "$root/tasks" ] || exit 0
	valid_tasks "$root/tasks" || { log 'ERROR: invalid task list'; exit 1; }
	stamp=$(date +%Y%m%d%H%M)
	last=$(cat "$root/tasks.last" 2>/dev/null || true)
	[ "$last" != "$stamp" ] || exit 0
	printf '%s\n' "$stamp" > "$root/tasks.last"
	if [ "$(stat -c %s -- "$root/tasks.log")" -gt 200000 ]; then
		tail -n 200 -- "$root/tasks.log" > "$root/tasks.log.new" && mv -f -- "$root/tasks.log.new" "$root/tasks.log"
	fi
	command -v tmux >/dev/null || { log 'ERROR: tmux missing'; exit 1; }
	dir=$(readlink -f -- "$dir") || { log 'ERROR: server directory missing'; exit 1; }
	[ -d "$dir" ] || { log 'ERROR: server directory missing'; exit 1; }
	read -r nowhm nowday <<< "$(date +'%H%M %u')"
	mapfile -t rows < <(grep -v '^MSG|' "$root/tasks" || true)
	for row in "${rows[@]}"; do
		[ -n "$row" ] || continue
		IFS='|' read -r on time days action warn payload <<< "$row"
		[ "$on" = 1 ] || continue
		if [ "$action" = restart ] || [ "$action" = stop ]; then
			for w in ${warn//,/ }; do
				read -r hm wd <<< "$(date -d "+$w minutes" +'%H%M %u')"
				if [ "$hm" = "$time" ] && [[ "$days" == *"$wd"* ]] && managed; then
					say "say $(message_for "$action" "$w")" && log "Warning sent for $action in $w minute(s)" || log 'ERROR: warning could not be sent'
				fi
			done
		fi
		[ "$nowhm" = "$time" ] && [[ "$days" == *"$nowday"* ]] || continue
		exec 9>"$dir/.serverhome-control.lock"
		if ! flock -w 10 9; then log "ERROR: another server operation is in progress; $action skipped"; exec 9>&-; continue; fi
		log "Running task: $action"
		case "$action" in
			restart) if stop_server; then start_server || true; fi;;
			stop) stop_server || true;;
			start) start_server || true;;
			command)
				if managed; then
					cmd=$(printf %s "$payload" | base64 -d)
					say "$cmd" && log 'Command sent' || log 'ERROR: command could not be sent'
				else log 'SKIPPED: no managed session'; fi;;
		esac
		exec 9>&-
	done
	;;
*) echo 'Invalid scheduler operation.' >&2; exit 1;;
esac
