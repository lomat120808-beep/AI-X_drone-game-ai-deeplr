from pathlib import Path
import hashlib,json,csv
r=Path(__file__).resolve().parents[1]
manifest=json.loads((r/'docs/file_manifest.json').read_text(encoding='utf-8'))
for row in manifest:
 p=r/row['path']
 assert p.exists(),str(p)
 assert hashlib.sha256(p.read_bytes()).hexdigest()==row['sha256'],str(p)
info=json.loads((r/'results/test/run_info.json').read_text(encoding='utf-8-sig'))
for name,h in info['model_sha256'].items():
 assert hashlib.sha256((r/'models'/name).read_bytes()).hexdigest().lower()==h.lower(),name
total=0
for split in ('test','validation'):
 for part,n in (('main',800),('relocation',200)):
  files=[p for p in (r/'results'/split/part).glob('*.csv') if '.traj.' not in p.name and p.name!='runs_summary.csv']
  assert len(files)==12,(split,part,len(files))
  keys=None
  for p in files:
   with p.open(encoding='utf-8-sig',newline='') as f: rows=list(csv.DictReader(f))
   assert len(rows)==n,(p,len(rows))
   total+=len(rows)
print(f'PASS: {len(manifest)} file hashes, 10 model hashes, {total} evaluation rows')
