#!/bin/bash
# Shell de connexion d'un compte Linux restreint ServerHome : n'exécute que « serverhome-ctl <commande> [hex…] »,
# qui est transmis au script de pilotage root (sudo sous l'identité du propriétaire). Rien d'autre : ni shell, ni SFTP, ni scp.
owner='@OWNER@'
ctl="/usr/local/lib/serverhome/ctl-$owner"

if [ "${1:-}" != "-c" ] || [ $# -ne 2 ]; then
  echo "SERVERHOME_RESTRICTED $owner"
  echo "This account can only be used from ServerHome." >&2
  exit 1
fi

case "$2" in
  *$'\n'*|*$'\r'*) echo "Refused." >&2; exit 1 ;;
esac

set -f
read -r -a parts <<< "$2"
[ "${#parts[@]}" -ge 2 ] && [ "${#parts[@]}" -le 4 ] && [ "${parts[0]}" = "serverhome-ctl" ] || { echo "Refused." >&2; exit 1; }
[[ "${parts[1]}" =~ ^[a-z]+$ ]] || { echo "Refused." >&2; exit 1; }
for ((i = 2; i < ${#parts[@]}; i++)); do
  [[ "${parts[$i]}" =~ ^[0-9a-fA-F]+$ ]] || { echo "Refused." >&2; exit 1; }
done

exec sudo -n -u "$owner" "$ctl" "${parts[@]:1}"
