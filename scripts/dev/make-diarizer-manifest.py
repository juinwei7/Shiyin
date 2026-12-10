#!/usr/bin/env python3
"""產生說話者辨識模型的檔案清單（design §132.3）：Sources/Shiyin/Transcribe/DiarizerFiles+Manifest.swift

下載來源選了鏡像時，拾音自己下載 FluidAudio 的說話者辨識模型，每個檔比對這份清單的大小和 SHA-256。
清單從 Hugging Face 官方下載、算出來；LFS 的檔同時比對官方 API 給的 SHA-256。

用到的檔案同 FluidAudio 從官方下載的那一份（ModelHub.repoIncludeRule）：
- 必要的模型資料夾（ModelNames.OfflineDiarizer.requiredModels、ModelNames.Diarizer.requiredModels）裡的每個檔
- 根目錄的 .json、.txt

升級 FluidAudio、Repo.diarizer.revision 換了：改 REVISION（和 BUNDLES，如果 FluidAudio 改了必要的模型）再跑一次。

    python3 scripts/dev/make-diarizer-manifest.py
"""
import hashlib
import json
import os
import sys
import urllib.parse
import urllib.request

REPO = "FluidInference/speaker-diarization-coreml"
REVISION = "df2625ac79a7ac6b65ad868fee6d80f320da4232"   # FluidAudio 0.17.7 的 Repo.diarizer.revision
BUNDLES = [
    # 離線辨識（OfflineDiarizerManager）
    "Segmentation.mlmodelc", "FBank.mlmodelc", "Embedding.mlmodelc", "PldaRho.mlmodelc",
    # 短句再確認（SpeakerRecheck → DiarizerModels）
    "pyannote_segmentation.mlmodelc", "wespeaker_v2.mlmodelc",
]
OFFICIAL = "https://huggingface.co"
OUT = os.path.join(os.path.dirname(__file__), "..", "..", "Sources", "Shiyin", "Transcribe", "DiarizerFiles+Manifest.swift")


def get_json(url):
    with urllib.request.urlopen(url, timeout=60) as r:
        return json.load(r)


def tree(path="", recursive=False):
    url = f"{OFFICIAL}/api/models/{REPO}/tree/{REVISION}"
    if path:
        url += "/" + urllib.parse.quote(path)
    if recursive:
        url += "?recursive=true"
    return get_json(url)


def main():
    entries = [e for e in tree() if e["type"] == "file" and e["path"].endswith((".json", ".txt"))]
    for bundle in BUNDLES:
        files = [e for e in tree(bundle, recursive=True) if e["type"] == "file"]
        if not files:
            sys.exit(f"{bundle} 在 {REVISION} 裡沒有檔案")
        entries += files
    entries.sort(key=lambda e: e["path"])

    rows = []
    for e in entries:
        path = e["path"]
        url = f"{OFFICIAL}/{REPO}/resolve/{REVISION}/{urllib.parse.quote(path)}"
        h = hashlib.sha256()
        size = 0
        with urllib.request.urlopen(url, timeout=120) as r:
            while chunk := r.read(1 << 20):
                h.update(chunk)
                size += len(chunk)
        digest = h.hexdigest()
        if size != e["size"]:
            sys.exit(f"{path}：大小 {size}，官方 API 寫 {e['size']}")
        lfs = (e.get("lfs") or {}).get("oid")
        if lfs and lfs != digest:
            sys.exit(f"{path}：SHA-256 跟官方 API 的 LFS 不同")
        rows.append((path, size, digest))
        print(f"{size:>10}  {digest[:12]}  {path}")

    lines = [
        "// 由 scripts/dev/make-diarizer-manifest.py 產生，不要手動改（design §132.3）",
        "",
        "extension DiarizerFiles {",
        f"    /// {REPO} 的固定版本（同 FluidAudio 的 Repo.diarizer.revision）",
        f'    static let revision = "{REVISION}"',
        "",
        "    /// 拾音用到的檔：路徑（相對於模型資料夾）、大小、SHA-256",
        "    static let manifest: [File] = [",
    ]
    lines += [f'        File(path: "{p}", size: {s}, sha256: "{d}"),' for p, s, d in rows]
    lines += ["    ]", "}", ""]
    with open(OUT, "w", encoding="utf-8") as f:
        f.write("\n".join(lines))
    print(f"{len(rows)} 個檔，{sum(s for _, s, _ in rows)} bytes → {os.path.normpath(OUT)}")


if __name__ == "__main__":
    main()
