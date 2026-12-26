#!/usr/bin/env bash
# Run each M02 size in its own session. Include the test runner and PDF worker in sampled RSS.
set -euo pipefail
out="$PWD/artifacts/material-ai"
mkdir -p "$out"
export DOCSET_M02_IMAGES="$RUNNER_TEMP/material-images"
"$DOCSET_PDF_PYTHON" - <<'PY'
from pathlib import Path
import os
from PIL import Image, ImageDraw

folder = Path(os.environ["DOCSET_M02_IMAGES"])
folder.mkdir(exist_ok=True)
for index in range(1, 101):
    with Image.new("RGB", (1200, 1600), "white") as image:
        ImageDraw.Draw(image).text((60, 90), f"Material {index}", fill="black", font_size=48)
        image.save(folder / f"sample-{index}.png")
PY
for count in 1 24 100; do
    start=$(date +%s%3N)
    setsid dotnet test tests/DocSet.Integration.Tests/DocSet.Integration.Tests.csproj -c Release --no-build --no-restore \
        --filter "FullyQualifiedName~MaterialAttachmentIntegrationTests.M02_series_${count}_files" \
        --results-directory "$out" --logger "trx;LogFileName=series-$count.trx" &
    pid=$!
    peak=0
    while kill -0 "$pid" 2>/dev/null; do
        rss=$(ps -eo sid=,rss= | awk -v id="$pid" '$1 == id { sum += $2 } END {print sum+0}')
        if ((rss > peak)); then peak=$rss; fi
        sleep 0.1
    done
    wait "$pid"
    grep -q '<Counters total="1" executed="1" passed="1"' "$out/series-$count.trx"
    ((peak > 0))
    printf '{"images":%d,"elapsedMs":%d,"peakSessionRssKiB":%d}\n' "$count" "$(($(date +%s%3N)-start))" "$peak" >> "$out/m02.jsonl"
done
