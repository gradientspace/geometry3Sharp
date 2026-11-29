"""Fetch the pinned ABC inputs at runtime on a GitHub-hosted runner and verify their recorded hashes."""
import argparse
from concurrent.futures import ThreadPoolExecutor
import gzip
import hashlib
import json
import os
from pathlib import Path
import subprocess

from common import json_write

MANIFEST=Path(__file__).parent/'corpus-sources.json'
MAX_ASSET_BYTES=64*1024*1024


def fetch(data,asset):
    path=data/asset['path']
    path.parent.mkdir(parents=True,exist_ok=True)
    if path.is_file() and path.stat().st_size <= MAX_ASSET_BYTES and hashlib.sha256(path.read_bytes()).hexdigest()==asset['sha256']:
        return
    fetched=path.with_suffix(path.suffix+'.download')
    try:
        subprocess.run(['curl','-fLsS','--retry','2','--max-time','60','--max-filesize',
                        str(MAX_ASSET_BYTES),asset['url'],'-o',str(fetched)],check=True)
        if fetched.stat().st_size>MAX_ASSET_BYTES:
            raise ValueError(f'download exceeds size budget for {asset["path"]}')
        if asset.get('gzip'):
            with gzip.open(fetched,'rb') as stream:
                contents=stream.read(MAX_ASSET_BYTES+1)
        else:
            contents=fetched.read_bytes()
        if len(contents)>MAX_ASSET_BYTES or hashlib.sha256(contents).hexdigest()!=asset['sha256']:
            raise ValueError(f'input exceeds size budget or hash changed for {asset["path"]}')
        path.write_bytes(contents)
    finally:
        fetched.unlink(missing_ok=True)


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('data',type=Path)
    parser.add_argument('--abc', action='store_true', help='kept for compatibility; ABC is the only corpus')
    args=parser.parse_args()
    if os.getenv('RUNNER_ENVIRONMENT') != 'github-hosted':
        parser.error('the ABC inputs are fetched only on a GitHub-hosted runner')
    data=args.data.resolve()
    data.mkdir(parents=True,exist_ok=True)
    manifest=json.loads(MANIFEST.read_text())
    assets = [a for a in manifest['assets'] if a['path'].startswith('abc/')]
    with ThreadPoolExecutor(max_workers=6) as executor:
        list(executor.map(lambda asset:fetch(data,asset),assets))
    json_write(data/'abc/index.json',{'files':manifest['abc_index']})
    print(f'Verified {len(assets)} ABC inputs')


if __name__=='__main__':
    main()
