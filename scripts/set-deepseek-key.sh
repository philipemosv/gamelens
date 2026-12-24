#!/usr/bin/env bash
# Stores the DeepSeek API key for the analyzer Lambda in SSM Parameter Store (SecureString, free tier).
# Run it yourself in a real terminal. The key is read without echo; it never reaches the shell
# history, and it goes to the AWS CLI through stdin, not the command line (visible in `ps`).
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

printf '{"Name":"/gamelens/deepseek-api-key","Type":"SecureString","Overwrite":true,"Value":"%s"}' "$KEY" |
  aws ssm put-parameter --cli-input-json file:///dev/stdin \
    --profile gamelens-admin --region us-east-2 --query Version --output text >/dev/null
unset KEY
echo "Stored /gamelens/deepseek-api-key (us-east-2)."
