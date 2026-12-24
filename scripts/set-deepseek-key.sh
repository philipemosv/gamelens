#!/usr/bin/env bash
# Stores the DeepSeek API key for the analyzer Lambda in SSM Parameter Store (SecureString, free tier).
# Run it yourself in a real terminal. The key is read without echo; it never reaches the shell
# history or the command line (visible in `ps`): it goes to the AWS CLI in a temporary file only
# this user can read, deleted right after. (The CLI cannot read --cli-input-json from a pipe.)
set -euo pipefail

read -rsp "DeepSeek API key: " KEY
echo
if [ -z "$KEY" ]; then
  echo "Empty key, nothing stored." >&2
  exit 1
fi
case "$KEY" in
  *'"'* | *'\'* | *[[:space:]]*) echo "Unexpected characters in the key, nothing stored." >&2; exit 1 ;;
esac

umask 077
INPUT=$(mktemp)
trap 'rm -f "$INPUT"' EXIT
printf '{"Name":"/gamelens/deepseek-api-key","Type":"SecureString","Overwrite":true,"Value":"%s"}' "$KEY" > "$INPUT"
unset KEY
aws ssm put-parameter --cli-input-json "file://$INPUT" \
  --profile gamelens-admin --region us-east-2 --query Version --output text >/dev/null
echo "Stored /gamelens/deepseek-api-key (us-east-2)."
