"""Compare a current book slice with dated, manually inspected affinity rewards."""
from collections import defaultdict
from pathlib import Path
import hashlib
import json
import re


def review(texts, current, verify, base, registry=None):
    if registry is None:
        registry = json.loads(Path(__file__).with_suffix('.json').read_bytes())
    book = registry['book']
    seen = defaultdict(set)
    invalid = 0
    for row in texts:
        if (row.get('endpoint') != '/character_book_index' or
                row.get('path_pattern') != 'characters_book[*].chara_name'):
            continue
        ident, name = str(row.get('character_id')), row.get('source_jp')
        if not re.fullmatch('[1-9][0-9]*', ident) or not isinstance(name, str) or not name.strip():
            invalid += 1
            continue
        seen[ident].add(hashlib.sha256(name.encode()).hexdigest())

    # Never synthesize a URL for a character that has not been inspected.
    owners, routes = {}, []
    for ident, item in book.items():
        if item.get('no_18') is True and 'badge' not in item:
            continue
        key = item['badge']
        if not re.fullmatch(r'badge[0-9]{6}', key) or not re.fullmatch('[0-9a-f]{64}', item['source_sha256']):
            raise ValueError('Invalid badge evidence')
        for suffix in (['', '.png'] if item['png_alias'] else ['']):
            url = base + 'namecard/' + key + suffix
            if url in owners:
                raise ValueError('Duplicate affinity badge')
            owners[url] = ident
            routes.append(dict(url=url, source_hashes=[item['source_sha256']]))
    issues = defaultdict(set)
    for row in verify(routes):
        if row['state'] == 'review':
            issues[owners[row['url']]].add(row['reason'])
    for row in current:
        url = row['url']
        if url in owners:
            if row['state'] == 'review':
                issues[owners[url]].add(row['reason'])
        else:
            # A namecard URL is only a hint. A new reward must be verified on screen.
            hint = re.fullmatch(r'badge([0-9]{4})[0-9]{2}(?:\.png)?', url.split('/')[-1])
            if hint and hint[1] in book:
                issues[hint[1]].add('unreviewed_variant')
    rows = []
    for ident in sorted(seen.keys() | book.keys(), key=int):
        item = book.get(ident)
        if not item:
            issues[ident].add('inspect_reward')
        elif ident in seen and seen[ident] != {item['name_sha256']}:
            issues[ident].add('identity_changed')
        rows.append(dict(character_id=int(ident), observed=ident in seen,
                         prior_badge=item.get('badge') if item else None,
                         no_18_at_inspection=bool(item and item.get('no_18')),
                         review=sorted(issues[ident]), auto_publish=False))
    return dict(checked=registry['checked'], observed=len(seen), invalid=invalid,
                unobserved=sorted(map(int, book.keys()-seen.keys())),
                review=[r['character_id'] for r in rows if r['review']],
                routes=routes, rows=rows)
