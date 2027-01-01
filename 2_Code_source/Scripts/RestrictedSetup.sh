#!/bin/bash
# Lancé en root (sudo) par ServerHome : crée, liste, modifie ou supprime un compte Linux restreint (console + démarrage/arrêt).
# Usage : RestrictedSetup.sh <create|password|delete|list> <propriétaire> <utilisateur> <dossier-de-travail>
set -u
export LC_ALL=C

action=${1:-}; owner=${2:-}; user=${3:-}; staging=${4:-}
lib=/usr/local/lib/serverhome
sshd_dir=/etc/ssh/sshd_config.d

fail() { echo "$*" >&2; exit 1; }

[ "$(id -u)" -eq 0 ] || fail "This script must run as root."
[[ "$owner" =~ ^[a-z_][a-z0-9_-]*$ ]] || fail "Unsupported owner account name."
id "$owner" >/dev/null 2>&1 || fail "Unknown owner account."
trap '[ -n "$staging" ] && [ -f "$staging/password" ] && { shred -u "$staging/password" 2>/dev/null || rm -f "$staging/password"; }' EXIT

reload_ssh() { systemctl reload ssh 2>/dev/null || systemctl reload sshd 2>/dev/null || true; }

# Compte créé par ServerHome pour ce propriétaire (et seulement lui : jamais un compte quelconque).
is_ours() { [ -f "/etc/sudoers.d/serverhome-$1" ] && grep -q -- "(${owner}) NOPASSWD: $lib/ctl-$owner " "/etc/sudoers.d/serverhome-$1"; }

check_user() {
  [[ "$user" =~ ^[a-z][a-z0-9_-]{2,30}$ ]] || fail "Invalid account name (3 to 31 characters: lowercase letters, digits, - and _)."
  [ "$user" != "$owner" ] || fail "The restricted account must differ from the owner account."
}

check_password_file() {
  [ -f "$staging/password" ] || fail "Missing password file."
  [ "$(head -n 1 "$staging/password" | cut -d: -f1)" = "$user" ] || fail "Password file does not match the account."
}

remove_ssh_rules() {
  rm -f -- "$sshd_dir/zz-serverhome-$1.conf"
}

case "$action" in
  list)
	for f in /etc/sudoers.d/serverhome-*; do
	  [ -f "$f" ] || continue
	  name=${f##*/serverhome-}
	  if grep -q -- "(${owner}) NOPASSWD: $lib/ctl-$owner " "$f"; then echo "$name"; fi
	done
	;;

  create)
	check_user
	check_password_file
	[ -f "$staging/ctl.sh" ] && [ -f "$staging/shell.sh" ] || fail "Missing script files."
	id "$user" >/dev/null 2>&1 && fail "An account named $user already exists."
	command -v sudo >/dev/null 2>&1 && command -v visudo >/dev/null 2>&1 || fail "sudo is required."

	install -d -o root -g root -m 755 "$lib" || fail "Could not create $lib."
	install -o root -g root -m 755 "$staging/ctl.sh" "$lib/ctl-$owner" || fail "Could not install the control script."
	sed "s/@OWNER@/$owner/g" "$staging/shell.sh" > "$lib/shell-$owner.new" || fail "Could not prepare the login shell."
	chown root:root "$lib/shell-$owner.new" && chmod 755 "$lib/shell-$owner.new" && mv -f "$lib/shell-$owner.new" "$lib/shell-$owner" || fail "Could not install the login shell."

	useradd -m -s "$lib/shell-$owner" -c "ServerHome restricted account ($owner)" "$user" || fail "useradd failed."
	if ! chpasswd < "$staging/password"; then userdel -r "$user" >/dev/null 2>&1; fail "Could not set the password."; fi

	tmp=$(mktemp) || { userdel -r "$user" >/dev/null 2>&1; fail "mktemp failed."; }
	printf '%s ALL=(%s) NOPASSWD: %s *\n' "$user" "$owner" "$lib/ctl-$owner" > "$tmp"
	if ! visudo -cf "$tmp" >/dev/null 2>&1; then rm -f "$tmp"; userdel -r "$user" >/dev/null 2>&1; fail "The sudoers rule was rejected."; fi
	install -o root -g root -m 440 "$tmp" "/etc/sudoers.d/serverhome-$user"; rm -f "$tmp"

	# Interdit redirections de ports, X11 et agent pour ce compte, si sshd lit /etc/ssh/sshd_config.d (sinon : ignoré).
	if [ -d "$sshd_dir" ] && grep -qsE '^[[:space:]]*Include[[:space:]].*sshd_config\.d' /etc/ssh/sshd_config && command -v sshd >/dev/null 2>&1; then
	  printf 'Match User %s\n    AllowTcpForwarding no\n    X11Forwarding no\n    AllowAgentForwarding no\n    PermitTunnel no\n    PermitTTY no\n' "$user" > "$sshd_dir/zz-serverhome-$user.conf"
	  if sshd -t 2>/dev/null; then reload_ssh; else remove_ssh_rules "$user"; echo "NOTE: SSH restrictions could not be applied." >&2; fi
	else
	  echo "NOTE: SSH restrictions could not be applied." >&2
	fi
	echo OK
	;;

  password)
	check_user
	check_password_file
	is_ours "$user" || fail "Not a ServerHome restricted account of $owner."
	chpasswd < "$staging/password" || fail "Could not set the password."
	echo OK
	;;

  delete)
	check_user
	is_ours "$user" || fail "Not a ServerHome restricted account of $owner."
	pkill -KILL -u "$user" >/dev/null 2>&1
	if ! userdel -r "$user" >/dev/null 2>&1 && id "$user" >/dev/null 2>&1; then fail "userdel failed."; fi
	rm -f -- "/etc/sudoers.d/serverhome-$user"
	remove_ssh_rules "$user"
	reload_ssh
	remaining=0
	for f in /etc/sudoers.d/serverhome-*; do
	  [ -f "$f" ] && grep -q -- "(${owner}) NOPASSWD: $lib/ctl-$owner " "$f" && remaining=1
	done
	if [ "$remaining" -eq 0 ]; then rm -f -- "$lib/ctl-$owner" "$lib/shell-$owner"; fi
	echo OK
	;;

  *)
	fail "Unknown action."
	;;
esac
