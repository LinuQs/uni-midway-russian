"""Encode the reviewed dictionary. No game archive or index is shipped."""
import gzip, json, struct, sys
from pathlib import Path

root = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(root / 'pack'))
from build import load, normalize, need

translations = load(root / 'locale/uni-ru.json')
hashes = load(root / 'locale/english-sha256.json')
need(hashes.keys() == translations.keys(), 'Dictionary and English fingerprints differ')
rows = [[k, hashes[k], normalize(v)] for k, v in translations.items()]
if sys.argv[1] != '-':
    need(rows == load(Path(sys.argv[1]) / 'catalog.json'), 'Reference catalog mismatch')
with gzip.open(sys.argv[2], 'wb') as out:
    out.write(struct.pack('<I', len(rows)))
    for row in rows:
        for field in row:
            data = field.encode('utf-8')
            out.write(struct.pack('<I', len(data)))
            out.write(data)
