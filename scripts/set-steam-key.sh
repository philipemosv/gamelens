#!/usr/bin/env bash
# Stores the Steam Web API key (used to import the Steam app catalog) in SSM Parameter Store
# (SecureString, free tier). Run it yourself in a real terminal. The key is read without echo; it
# never reaches the shell history or the command line (visible in `ps`): it goes to the AWS CLI
# in a temporary file only this user can read, deleted right after.
set -euo pipefail

read -rsp "Steam Web API key: " KEY
echo
if [ -z "$KEY" ]; then
  echo "Empty key, nothing stored." >&2
  exit 1
fi
case "$KEY" in
  *[!A-Fa-f0-9]*) echo "A Steam Web API key has only hexadecimal characters; nothing stored." >&2; exit 1 ;;
esac

umask 077
INPUT=$(mktemp)
trap 'rm -f "$INPUT"' EXIT
printf '{"Name":"/gamelens/steam-api-key","Type":"SecureString","Overwrite":true,"Value":"%s"}' "$KEY" > "$INPUT"
unset KEY
aws ssm put-parameter --cli-input-json "file://$INPUT" \
  --profile gamelens-admin --region us-east-2 --query Version --output text >/dev/null
echo "Stored /gamelens/steam-api-key (us-east-2)."
