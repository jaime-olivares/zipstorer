#!/usr/bin/env bash
set -euo pipefail

script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
samples_dir="$script_dir/SharpCompressSamples"
revision="f13ee8245915f1acb0886d645c96922c543e865f"
api_url="https://api.github.com/repos/adamhathcock/sharpcompress/contents/tests/TestArchives/Archives?ref=$revision"

if ! command -v curl >/dev/null 2>&1; then
    echo "error: curl is required to download the SharpCompress sample archives" >&2
    exit 1
fi

if ! command -v python3 >/dev/null 2>&1; then
    echo "error: python3 is required to parse the GitHub sample listing" >&2
    exit 1
fi

mkdir -p "$samples_dir"

archive_names="$(curl --fail --location --retry 3 --silent --show-error \
    --header 'Accept: application/vnd.github+json' \
    --header 'User-Agent: zipstorer-sample-loader' \
    "$api_url" | python3 -c '
import json
import sys

for item in json.load(sys.stdin):
    name = item.get("name", "")
    if item.get("type") == "file" and name.lower().endswith((".zip", ".zipx")):
        print(name)
')"
if [[ -z "$archive_names" ]]; then
    echo "error: no ZIP or ZIPX sample archives found in the pinned SharpCompress directory" >&2
    exit 1
fi

count=0
while IFS= read -r archive_name; do
    [[ -n "$archive_name" ]] || continue

    destination="$samples_dir/$archive_name"
    temporary_file="$(mktemp "$samples_dir/.${archive_name}.XXXXXX")"
    if ! curl --fail --location --retry 3 --silent --show-error \
        "https://raw.githubusercontent.com/adamhathcock/sharpcompress/$revision/tests/TestArchives/Archives/$archive_name" \
        --output "$temporary_file"; then
        rm -f "$temporary_file"
        echo "error: failed to download $archive_name" >&2
        exit 1
    fi

    mv "$temporary_file" "$destination"
    count=$((count + 1))
done <<< "$archive_names"

printf 'Downloaded %s SharpCompress sample archives to %s\n' "$count" "$samples_dir"
