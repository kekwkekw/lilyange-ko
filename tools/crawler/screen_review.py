"""Reconcile on-screen promotions and synthetic news lines before date/delta filtering."""
from collections import defaultdict
from pathlib import Path
import hashlib
import json
import re

if __package__:
    from . import affinity_badges
else:
    import affinity_badges

BASE = 'https://lilyange.webaccel.saikyo.biz/img/'
PROMO = re.compile(r'(?:banner|landing|mloginpass|mloginbonus|mshop|mexchange|help|chapter|carnival|mgacha)/[A-Za-z0-9_.+/-]+')
ITEM = re.compile(r'carnival_canvas\.item[A-Z][0-9]+\.name')
BADGE = re.compile(r'namecard/badge[0-9]{6}(?:\.png)?')


def source(obs, name):
    # On a merged replay an empty current slice is meaningful.
    current = obs / ('current_' + name + '.jsonl')
    return current if current.is_file() else obs / (name + '.jsonl')


def records(path):
    if path.is_file():
        with path.open('rb') as f:
            for line in f:
                if line.strip():
                    yield json.loads(line)


def emit(path, rows):
    path.write_text(''.join(json.dumps(x, ensure_ascii=False) + '\n' for x in rows), encoding='utf8')


def current_art(obs, inventory=None, png_dir=None):
    """Keep per-URL evidence, including failures. A cached name is not a binding."""
    if __package__:
        from .home_ads import exclusions, original_hashes
    else:
        from home_ads import exclusions, original_hashes
    if inventory is None:
        index = obs.parent/'images/index.json'
        if not index.is_file():
            return set(), {}
        inventory = json.loads(index.read_bytes())
        png_dir = index.parent/'png'
    blocked = set(exclusions())
    checks = defaultdict(list)
    for row in inventory:
        url = (row.get('url') or '').partition('?')[0].partition('#')[0]
        if not (url.startswith((BASE+'landing/', BASE+'mexchange/')) or
                (url.startswith(BASE) and BADGE.fullmatch(url[len(BASE):]))):
            continue
        name = row.get('file')
        fresh = row.get('source') != 'archive' and row.get('mode') not in ('archive','missing')
        if not (fresh and png_dir and name and name == Path(name).name):
            checks[url].append(set())
            continue
        try:
            checks[url].append(original_hashes(row, png_dir))
        except (OSError, ValueError):
            checks[url].append(set())
    common = {url: set.intersection(*hits) for url, hits in checks.items()}
    return ({u for u,h in common.items() if u.startswith(BASE+'landing/') and h & blocked},
            {u: sorted(h) for u,h in common.items() if not u.startswith(BASE+'landing/')})


def check_exchange(root, ko, compiled, observed):
    return check_art(root, ko, compiled, observed, 'exchange')


def check_art(root, ko, compiled, observed, kind):
    """Check the actual route even when multiple logos reuse one Korean file."""
    if not observed:
        return []
    def load(rel, key):
        path = root/rel
        return json.loads(path.read_bytes())[key] if path.is_file() else []
    ids = {r['url']:r['image_id'] for r in load('bindings/images.json','bindings') if r.get('kind')=='url'}
    catalog = {r['id']:r for r in load('authoring/ko/images/catalog.json','images')}
    results = []
    for item in observed:
        url = item['url']
        path = url[len(BASE):]
        if kind == 'badge':
            if not url.startswith(BASE) or not BADGE.fullmatch(path):
                raise ValueError('Invalid badge route')
        elif kind != 'exchange' or not url.startswith(BASE+'mexchange/') or not PROMO.fullmatch(path) or '..' in path:
            raise ValueError('Invalid exchange route')
        hashes = item['source_hashes']
        entry = compiled.get('url:'+url) or {}
        asset = catalog.get(ids.get(url)) or {}
        name = entry.get('file','')
        if not entry or entry.get('url') != url or entry.get('kind') != 'url':
            reason = 'missing_url'
        elif (not asset or asset.get('publication') != 'publish' or asset.get('sha256') != entry.get('sha256')
              or asset.get('size') != [entry.get('width'),entry.get('height')]):
            reason = 'binding_mismatch'
        elif (not re.fullmatch(r'images/[A-Za-z0-9_.-]+\.png',name) or not (ko/name).is_file()
              or hashlib.sha256((ko/name).read_bytes()).hexdigest() != entry['sha256']):
            reason = 'invalid_png'
        elif hashes is not None and asset.get('source_png_sha256') not in hashes:
            reason = 'source_changed' if hashes else 'source_unverified'
        else:
            reason = 'verified' if hashes else 'binding_only'
        results.append(dict(url=url, source_hashes=hashes, reason=reason,
                            state='url_bound' if reason in ('verified','binding_only') else 'review'))
    return results


def require_exchange(root, out, path):
    return require_art(root, out, path, 'exchange')


def require_art(root, out, path, kind):
    ko = out/'translations/ko'
    observed = json.loads(path.read_bytes())
    if not observed:
        raise ValueError(f'No {kind} observations')
    rows = check_art(root, ko, json.loads((ko/'images.json').read_bytes())['images'], observed, kind)
    errors = [r['url'][len(BASE):]+' '+r['reason'] for r in rows if r['state']=='review']
    if errors:
        label = 'Exchange logos' if kind == 'exchange' else 'Mission badges'
        raise ValueError(label+' need review: '+', '.join(errors))
    return len(rows)


def image_routes(obs, bound, layers, skipped=()):
    routes = defaultdict(set)
    for row in records(source(obs, 'urls')):
        url = row.get('url')
        if not isinstance(url, str) or not url.startswith(BASE):
            continue
        path = url[len(BASE):].partition('?')[0].partition('#')[0]
        if not (PROMO.fullmatch(path) or BADGE.fullmatch(path)) or '..' in path or '//' in path or path.endswith('/'):
            continue
        # Only store the public asset identity. Do not copy query parameters or player data.
        endpoint = row.get('endpoint') or ''
        routes[BASE+path].add(endpoint if re.fullmatch(r'/[a-z0-9_]+', endpoint) else 'unknown')
    for url, endpoints in sorted(routes.items()):
        state = 'url_bound' if url in bound else 'layer_bound' if url in layers else 'review'
        if state == 'review' and url in skipped:
            state = 'excluded'
        priority = url[len(BASE):].startswith(('banner/', 'landing/', 'mloginpass/', 'mshop/shopset', 'mshop/shop_popup', 'mexchange/'))
        yield dict(url=url, endpoints=sorted(endpoints), state=state, promotion=priority, auto_publish=False)


def covers(rules, item):
    # A bare item match or a partial translation is not evidence for the assembled label.
    for qty in ('1', '10000', '12,345'):
        source_line = f'・QA07が{item}を{qty}個獲得しました！'
        for rule in rules:
            if rule.get('endpoint') != '/__ui' or rule.get('method') != 'UI' or not rule.get('source_regex'):
                continue
            try:
                match = re.fullmatch(rule['source_regex'], source_line)
            except re.error:
                continue
            if not match:
                continue
            if rule.get('translate_captures'):
                return False
            fmt = rule.get('ko_format', '')
            def substitute(token):
                if len(token[1]) > 4 or int(token[1]) >= len(match.groups()):
                    return token[0]
                return match[int(token[1])+1] or ''
            rendered = re.sub(r'\{([0-9]+)\}', substitute, fmt)
            if (rendered.count('QA07') != 1 or qty not in rendered.replace('QA07','')
                    or not re.search('[가-힣]', rendered)
                    or re.search(r'[ぁ-ヺ一-鿿々ｦ-ﾝ]|\{[0-9]+\}', rendered)):
                return False
            break
        else:
            return False
    return True


def news(obs, rules, excluded):
    fields = defaultdict(set)
    for row in records(source(obs, 'texts')):
        key = row.get('path_pattern') or ''
        if row.get('endpoint') != '/carnival_index' or not ITEM.fullmatch(key):
            continue
        item = row.get('source_jp')
        if not isinstance(item, str) or not item.strip() or len(item)>128 or re.search(r'[<>\r\n]',item):
            continue
        fields[item].add(key)
    for item, paths in sorted(fields.items()):
        h = hashlib.sha256(item.encode()).hexdigest()
        example = f'・QA07が{item}を10000個獲得しました！'
        held = h in excluded or hashlib.sha256(example.encode()).hexdigest() in excluded
        state = 'excluded' if held else 'template_match' if covers(rules, item) else 'review'
        yield dict(source_sha256=h, fields=sorted(paths), sample=None if held else example,
                   state=state, auto_publish=False)


def reward_labels(obs, rules, ui, excluded):
    if __package__:
        from .ui_match import complete_template, complete_ui
    else:
        from ui_match import complete_template, complete_ui
    samples = {}
    for row in records(source(obs, 'texts')):
        ep, path = row.get('endpoint'), row.get('path_pattern') or ''
        if ep not in ('/carnival_index', '/carnival_reward'):
            continue
        for qty in ('100', '10,000'):
            samples[qty+'以上'] = qty
        if not re.fullmatch(r'carnival_canvas\.name[AB]|carnival_reward\.reward_[AB]\[\*\]\.name', path):
            continue
        name = row.get('source_jp')
        if isinstance(name, str) and re.fullmatch(r'[^<>\r\n]{1,64}', name):
            samples[name+'の報酬'] = name
    for text, part in sorted(samples.items()):
        held = any(hashlib.sha256(s.encode()).hexdigest() in excluded for s in (part, text))
        hit = complete_ui(text, ui.get(text))
        if not held and not hit:
            for rule in rules:
                if rule.get('method') != 'UI' or rule.get('endpoint') != '/__ui' or not rule.get('source_regex'):
                    continue
                try:
                    if complete_template(text, rule) and (not part[0].isdigit() or
                            part in rule['ko_format'] or '{0}' in rule['ko_format']):
                        hit = True
                        break
                except re.error:
                    continue
        yield dict(sample=None if held else text, auto_publish=False,
                   state='excluded' if held else 'matched' if hit else 'review')


def audit(obs, cdn, out, *, text_only=False, excluded=None, inventory=None, png_dir=None):
    obs, cdn, out = map(Path, (obs, cdn, out))
    out.mkdir(parents=True, exist_ok=True)
    ko = cdn/'translations/ko'
    def read(file, default):
        p=ko/file
        return json.loads(p.read_bytes()) if p.is_file() else default
    if excluded is None:
        import sys
        sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
        from lily_cdn import ReviewIndex
        excluded = ReviewIndex(cdn).excluded
    excluded = set(excluded)
    if (cdn/'review/asset_dispositions.json').exists():
        decisions = cdn/'review/asset_dispositions.json'
        excluded.update(h for row in json.loads(decisions.read_bytes())['units']
                        for h in row['source_sha256s'])
    rules = read('api_templates.json', [])
    lines = list(news(obs, rules, excluded))
    rewards = list(reward_labels(obs, rules, read('ui.json', {}), excluded))
    emit(out/'composed_rewards.jsonl', rewards)
    emit(out/'composed_news.jsonl', lines)
    result = dict(news_items=len(lines), news_review=sum(x['state']=='review' for x in lines),
                  reward_labels=len(rewards), reward_review=sum(x['state']=='review' for x in rewards),
                  text_input=source(obs,'texts').is_file())
    if not text_only:
        compiled = read('images.json', {}).get('images', {})
        bound = {k[4:] for k in compiled if k.startswith('url:')}
        g = read('display/gacha.json', {})
        layers = {s.get('url') for s in g.get('routes', {}).values()} if g.get('enabled') else set()
        skipped, originals = current_art(obs, inventory, png_dir)
        images = list(image_routes(obs, bound, layers, skipped))
        exchange = [r for r in images if r['url'].startswith(BASE+'mexchange/')]
        logos = check_exchange(cdn, ko, compiled,
                               [dict(url=r['url'],source_hashes=originals.get(r['url'])) for r in exchange])
        for row, logo in zip(exchange, logos):
            row.update(logo)
        (out/'exchange_logos.json').write_text(json.dumps(logos, indent=2)+'\n', encoding='utf8')
        result['exchange_review'] = [r['url'][len(BASE):] for r in logos if r['state']=='review']
        badges = [r for r in images if BADGE.fullmatch(r['url'][len(BASE):])]
        checks = check_art(cdn, ko, compiled,
                           [dict(url=r['url'],source_hashes=originals.get(r['url'])) for r in badges], 'badge')
        for row, check in zip(badges, checks):
            row.update(check)
        (out/'mission_badges.json').write_text(json.dumps(checks, indent=2)+'\n', encoding='utf8')
        result['badge_review'] = [r['url'][len(BASE):] for r in checks if r['state']=='review']
        result['badge_observed'] = len(checks)
        book = affinity_badges.review(records(source(obs, 'texts')), checks,
                                      lambda rows: check_art(cdn, ko, compiled, rows, 'badge'), BASE)
        (out/'affinity_badges.json').write_text(json.dumps(book, indent=2)+'\n', encoding='utf8')
        (out/'affinity_routes.json').write_text(json.dumps(book['routes'], indent=2)+'\n', encoding='utf8')
        result.update(book_observed=book['observed'], book_missing=len(book['unobserved']),
                      book_invalid=book['invalid'], affinity_review=book['review'])
        emit(out/'observed_promotions.jsonl', images)
        result.update(image_routes=len(images), image_review=sum(x['state']=='review' for x in images),
                      image_excluded=sum(x['state']=='excluded' for x in images),
                      promotion_review=[x['url'][len(BASE):] for x in images if x['promotion'] and x['state']=='review'],
                      image_input=source(obs,'urls').is_file())
    return result
