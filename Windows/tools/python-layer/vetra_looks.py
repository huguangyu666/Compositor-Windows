"""Search a local visual reference catalog without executing asset code."""
import argparse
import json
from pathlib import Path

DEFAULT = Path(__file__).with_name('looks')/'catalog.json'


def search(query='', catalog=DEFAULT):
    path = Path(catalog).resolve()
    words = set(query.casefold().split())
    items = []
    for row in json.loads(path.read_text(encoding='utf-8-sig')):
        haystack = ' '.join([row['id'], row['title'], *row['tags']]).casefold()
        if not all(word in haystack for word in words):
            continue
        entry = dict(row)
        for key in ('source', 'preview'):
            if key not in entry:
                continue
            file = (path.parent/entry[key]).resolve()
            if not file.is_relative_to(path.parent) or not file.is_file():
                raise ValueError(f"Invalid {key} for {entry['id']}")
            entry[key] = str(file)
        items.append(entry)
    return items


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('query', nargs='?', default='')
    parser.add_argument('--catalog', type=Path, default=DEFAULT)
    args = parser.parse_args()
    print(json.dumps(search(args.query, args.catalog), indent=2, ensure_ascii=False))
