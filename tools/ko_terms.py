"""Korean editorial decisions. Never rewrites translations or source keys."""
import json
import re
from collections import defaultdict
from pathlib import Path

POLICY = 'policy/terminology_ko.json'
NUMBER = re.compile(r'(?<![0-9A-Za-z.,])([1-9][0-9]{0,2}(?:,[0-9]{3})+|[1-9][0-9]*|0)(으로|로)(?=\s|[.!?,(]|$)')
JP_RESIDUAL = re.compile(r'[ぁ-んァ-ヶ一-龥゛゜]')

def read(path):
    return json.loads(path.read_text(encoding='utf-8-sig'))

def allowed_ids(entries, held):
    """An old or provisional translation may veto disagreement but cannot authorize a new route."""
    variants = defaultdict(set)
    for _, e in entries.values():
        if e['publication'] == 'publish':
            variants[e['source_sha256']].add(e['translation_ko'])
    return {key for key, (_, e) in entries.items()
            if e['publication'] == 'publish' and e['review_status'] == 'accepted'
            and e['source_sha256'] not in held and len(variants[e['source_sha256']]) == 1}

def approved_pairs(root):
    """Use the same authority for crawler hints, names and sample selection."""
    import lily_cdn
    _,entries=lily_cdn.load_authoring(root)
    held=lily_cdn.ReviewIndex(root).excluded
    ids=allowed_ids(entries,held)
    terms=Terms(root)
    trusted={}
    for key in ids:
        e=entries[key][1]
        jp,ko=e['source_jp'],e['translation_ko']
        if not terms.issues(jp,ko):
            trusted[jp]=ko
    return trusted

class Terms:
    def __init__(self, root):
        path = Path(root)/POLICY
        if not path.exists():
            path = Path(__file__).parent/'crawler'/'terminology_ko.json'
        self.rules = read(path) if path.is_file() else {}
        self.terms = {**self.rules.get('project_terms',{}), **self.rules.get('user_terms',{})}
        self.names = self.rules.get('reviewed_names',{})
        self.retired = self.rules.get('retired',{})
        self.old = re.compile('|'.join(map(re.escape,self.retired))) if self.retired else None

    def hints(self, jp, speaker=''):
        choices = {**self.terms, **self.rules.get('speaker_titles',{}).get(speaker,{})}
        hints = {s:k for s,k in choices.items() if s == jp or (s in jp and
                 (s not in ('シュー','スゥ') or re.search(re.escape(s)+r'[（(]',jp)))}
        hints.update((s,k) for s,k in self.names.items() if s==jp or ('(' in s and s in jp))
        return hints

    def issues(self, jp, ko, *, image=None):
        if not ko:
            return []
        errors = []
        if JP_RESIDUAL.search(ko) and ko not in self.rules.get('jp_allowlist', []):
            errors.append('Residual Japanese in Korean translation')
        if not self.rules:
            return errors
        compact = image in self.rules['compact_image_ids']
        for old in self.old.findall(ko):
            if compact and old in ('루나포스','루나스트라이크'):
                continue
            errors.append(f'{old} → {self.retired[old]}')
        if jp:
            if jp in self.names and self.names[jp]!=ko:
                errors.append(f'{jp} → {self.names[jp]}')
            required = [s for s in self.rules['required_in_labels'] if s in jp]
            if jp in self.terms:
                required.append(jp)
            for s in required:
                if self.terms[s] not in ko:
                    errors.append(f'{s} → {self.terms[s]}')
        for n, particle in NUMBER.findall(ko):
            # Sino-Korean integer reading. 일·칠·팔 have ㄹ. 십, 백, 천 take 으로.
            expected = '으로' if n.replace(',', '')[-1] in '036' else '로'
            if expected != particle:
                errors.append(f'{n}{particle} → {n}{expected}')
        return list(dict.fromkeys(errors))

    def export(self, out):
        if self.rules:
            (out/'terminology_ko.json').write_text(json.dumps(self.rules,ensure_ascii=False,indent=2)+'\n',encoding='utf-8')
            (out/'REVIEW_KO.md').write_text('# 리리안제 Stage A·B 공통 기준\n\n'+
                '\n'.join('- '+x for x in self.rules['guidance'])+
                '\n\n| 원문 | 표기 |\n|---|---|\n'+
                ''.join(f'| {s} | {k} |\n' for s,k in self.terms.items()),encoding='utf-8')

def check(root, entries, scenarios, patterns):
    """Check final Korean fields, including the scenario text after number expansion."""
    terms = Terms(root)
    if not terms.rules:
        return
    problems = []
    def inspect(key, ko, jp='', image=None):
        for issue in terms.issues(jp,ko,image=image):
            problems.append(f'{key} {issue}')
    for key,(_,e) in entries.items():
        if e['publication']=='publish':
            inspect(key,e['translation_ko'],e['source_jp'])
    for script,(_,doc) in scenarios.items():
        for key,fr in doc['fragments'].items():
            inspect(f'{script}/{key}',fr['t'])
    for p in patterns:
        inspect(p['id'],p['ko_format'])
    base=root/'authoring/ko'
    for file in (base/'reference').glob('*.jsonl'):
        with file.open(encoding='utf-8-sig') as f:
            for line in f:
                if line.strip():
                    row=json.loads(line)
                    inspect(row['source_id'],row['translation_ko'])
    if (base/'images/catalog.json').exists():
        for row in read(base/'images/catalog.json')['images']:
            if row['publication']=='publish':
                inspect(row['id'],row.get('translation_ko'),image=row['id'])
    if (base/'display/news.json').exists():
        news=read(base/'display/news.json')
        for k in ('translations','ui'):
            for jp,ko in news[k].items():
                inspect('news/'+jp[:24],ko,jp)
        for k,im in news['images'].items():
            inspect(k,im['caption'])
        for text in news['categories']:
            inspect('news/category',text)
    if (base/'display/gacha.json').exists():
        for key,route in read(base/'display/gacha.json')['routes'].items():
            for label in route['labels']:
                inspect(key,label[5])
    if problems:
        raise ValueError(f'Korean terminology ({len(problems)}): '+', '.join(problems[:12]))
