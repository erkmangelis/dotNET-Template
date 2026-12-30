#!/usr/bin/env bash
# Makes the certificate that encrypts the Data Protection keys in the database (the keys behind
# bearer tokens, refresh tokens and cookies) and prints it as one base64 line, ready for
# DATAPROTECTION_CERTIFICATE in .env or the DataProtection__Certificate key of the app's Secret.
# See docs/account-security.md. Keep the output secret: with it and a backup, tokens can be forged.
#
# Usage: bash scripts/dataprotection-certificate.sh           # prints the base64 value
#        echo "DATAPROTECTION_CERTIFICATE=$(bash scripts/dataprotection-certificate.sh)" >> .env
set -euo pipefail

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

# RSA, because the key ring encrypts with XML encryption, which needs an RSA key. Expiry is not
# checked when keys are read, so a long life only saves rotations.
openssl req -x509 -newkey rsa:3072 -sha256 -nodes -days 3650 \
  -subj "/CN=Acme.Notes Data Protection" \
  -keyout "$work/key.pem" -out "$work/cert.pem" 2>/dev/null

cat "$work/cert.pem" "$work/key.pem" | base64 | tr -d '\n'
echo
