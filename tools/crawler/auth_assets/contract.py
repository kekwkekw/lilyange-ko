from __future__ import annotations
import hashlib
import html
import json
import math
from pathlib import Path
import re
from urllib.parse import urlsplit, urlunsplit, parse_qsl

POLICY_PATH=Path(__file__).with_name('capture_policy.json')
POLICY_BYTES=POLICY_PATH.read_bytes()
POLICY=json.loads(POLICY_BYTES)
POLICY_HASH=hashlib.sha256(POLICY_BYTES).hexdigest()
SCHEMA='lilyange-auth-capture-v2'
SCHEMA_BROAD='lilyange-auth-capture-v3-broad'
TIER='official_authenticated_sanitized'
MAX_BYTES=64*1024*1024
URL_RE=re.compile(r'''(?:https?://|(?<![\w/])/?img/)[^\s<>"']+''',re.I)

FORBIDDEN_PII_EXACT={
    'user_id','viewer_id','dmm_id','player_id','account_id','member_id',
    'uid','uuid','sid','session_id','session_key','token','access_token',
    'refresh_token','auth_token','csrf_token','cookie','device_id','device_token',
    'imei','idfv','gaid','email','mail','password','secret','hash_key',
    'friend_code','invite_code','transfer_code','serial_code','receipt',
    'signature','ip','ip_address','dmm_viewer_id','dmm_onetime_token',
    'auth_key','session_token','login_token',
}
FORBIDDEN_PII_SUBSTRINGS=(
    'token','session','password','secret','cookie','viewer_id','dmm_id',
    'device_id','friend_code','transfer_code','receipt','email','auth_key',
)
BLOCKED_AUTH_ENDPOINTS=('character_data','verifychardata','create_session')

def is_blocked_auth_endpoint(ep:str)->bool:
    if not ep or not ep.startswith('/'):return True
    low=ep.lower()
    if any(b in low for b in BLOCKED_AUTH_ENDPOINTS):return True
    if 'login' in low and 'loginpass' not in low:return True
    return False

def is_forbidden_pii_key(key:str)->bool:
    if not isinstance(key,str) or not key:return False
    low=key.lower()
    if low in FORBIDDEN_PII_EXACT:return True
    return any(tok in low for tok in FORBIDDEN_PII_SUBSTRINGS)

def assert_no_pii_keys(node, ptr=''):
    if isinstance(node,dict):
        for k,v in node.items():
            if is_forbidden_pii_key(k):
                raise ValueError(f'Forbidden PII/auth key in capture payload: {ptr}/{k}')
            assert_no_pii_keys(v, f'{ptr}/{k}')
    elif isinstance(node,list):
        for i,v in enumerate(node):
            assert_no_pii_keys(v, f'{ptr}/{i}')

def clean_observed_url(value):
    value=html.unescape(value)
    if value.startswith(('/img/','img/')):
        return value.split('?',1)[0].split('#',1)[0]
    try:
        u=urlsplit(value)
        if u.scheme.lower() in ('https','http') and u.hostname and not u.username and not u.password:
            host=u.netloc
            return urlunsplit((u.scheme,host,u.path,'',''))
    except ValueError:pass
    return ''


def sanitize_broad_payload(node):
    """Strip PII/auth keys and URL query strings while preserving all game structure and text."""
    if isinstance(node,dict):
        return {k:sanitize_broad_payload(v) for k,v in node.items() if not is_forbidden_pii_key(k)}
    if isinstance(node,list):
        return [sanitize_broad_payload(v) for v in node]
    if isinstance(node,str) and node:
        return URL_RE.sub(lambda m:clean_observed_url(m.group()),node)
    return node

def broad_selectors(url='',form=None):
    pairs=list(parse_qsl(urlsplit(url).query,keep_blank_values=True))
    pairs+=list(form.items()) if isinstance(form,dict) else list(form or [])
    out={}
    for k,v in pairs:
        k=str(k).strip();v=str(v).strip()
        if not k or not v or k.lower()=='os' or is_forbidden_pii_key(k) or k.lower() in ('sign','hash'):
            continue
        if len(k)<=48 and len(v)<=64 and all(ch.isalnum() or ch in '_-' for ch in k) and all(ch.isalnum() or ch in '_.-' for ch in v):
            out[k]=v
    return dict(sorted(out.items()))

def no_duplicates(pairs):
    d={}
    for k,v in pairs:
        if k in d: raise ValueError('Duplicate JSON key')
        d[k]=v
    return d

def loads(raw):
    if len(raw)>MAX_BYTES: raise ValueError('JSON exceeds size limit')
    return json.loads(raw,object_pairs_hook=no_duplicates,parse_constant=lambda _: (_ for _ in ()).throw(ValueError('Non-finite JSON')))

def digest(raw):return hashlib.sha256(raw).hexdigest()
def compact(d):return json.dumps(d,ensure_ascii=False,separators=(',',':'),allow_nan=False).encode('utf-8')

def safe_url(value):
    if not isinstance(value,str):raise ValueError('URL must be text')
    if not value:return ''
    if value.startswith(('/img/','img/')):value='https://lilyange.webaccel.saikyo.biz/'+value.lstrip('/')
    u=urlsplit(value)
    if u.scheme!='https' or u.username or u.password or u.port not in (None,443):raise ValueError('Unapproved asset URL')
    if not u.path.startswith(tuple(POLICY['static_hosts'].get(u.hostname,[]))):raise ValueError('Unapproved asset host/path')
    if any(c.isspace() for c in value) or '\\' in value or '..' in u.path:raise ValueError('Invalid asset URL')
    return urlunsplit(('https',u.hostname,u.path,'',''))

def project(value,spec,strict=False):
    if value is None:return None
    if 'properties' in spec:
        if not isinstance(value,dict):raise ValueError('Expected JSON object')
        allowed=spec['properties']
        if strict and set(value)-set(allowed):raise ValueError('Unapproved fields in sanitized payload')
        return {k:project(v,allowed[k],strict) for k,v in value.items() if k in allowed}
    if 'elements' in spec:
        if isinstance(value,list):return [project(v,spec['elements'],strict) for v in value]
        if isinstance(value,dict) and all(re.fullmatch(r'[0-9]{1,12}',k) for k in value):
            return {k:project(v,spec['elements'],strict) for k,v in value.items()}
        raise ValueError('Expected array or numeric-key object')
    t=spec['type']
    if t=='number':
        if isinstance(value,bool) or not isinstance(value,(int,float)) or not math.isfinite(value):raise ValueError('Invalid numeric master field')
        return value
    if not isinstance(value,str):raise ValueError('Invalid master text field')
    if t=='url':
        try:clean=safe_url(value)
        except ValueError:
            if strict:raise
            return ''
        if strict and clean!=value:raise ValueError('Unsanitized asset URL')
        return clean
    if len(value)>200000:raise ValueError('Oversized text field')
    return value

def validate_payload(endpoint,payload,strict=True):
    spec=POLICY['endpoints'].get(endpoint)
    if spec is None:raise ValueError('Endpoint has no reviewed capture policy')
    if not isinstance(payload,dict):raise ValueError('Expected response object')
    result=project(payload,spec,strict)
    if not result:raise ValueError('No approved response root (error/unknown response)')
    # Required master identities avoid accepting a misleading empty success envelope.
    for root in ('characters_book','equipment_book'):
        if root in result:
            rows=result[root]
            if not isinstance(rows,list) or any(not isinstance(r,dict) or type(r.get('id')) is not int for r in rows):raise ValueError('Invalid book identity')
            if len({r['id'] for r in rows})!=len(rows):raise ValueError('Duplicate book identity')
    return result

def validate_broad_payload(endpoint,payload):
    if is_blocked_auth_endpoint(endpoint):
        raise ValueError('Auth/integrity endpoint is blocked from capture: '+str(endpoint))
    # Broad observations may be arrays or a text/HTML body, not just objects.
    # The caller has already parsed JSON; retain its root shape for discovery.
    assert_no_pii_keys(payload)
    return payload

def selectors(url='',form=None):
    pairs=list(parse_qsl(urlsplit(url).query,keep_blank_values=True))
    pairs+=list(form.items()) if isinstance(form,dict) else list(form or [])
    out={}
    for k,v in pairs:
        if k not in POLICY['selectors']:continue
        v=str(v)
        if not re.fullmatch(r'[0-9]{1,12}',v):raise ValueError('Selector must be a numeric public ID')
        if k in out and out[k]!=v:raise ValueError('Conflicting selectors')
        out[k]=v
    return dict(sorted(out.items()))

def payload_slice(raw):
    text=raw.decode('utf-8');dec=json.JSONDecoder();i=text.index('{')+1
    while True:
        while text[i].isspace() or text[i]==',':i+=1
        if text[i]=='}':raise ValueError('Missing payload')
        key,i=dec.raw_decode(text,i)
        while text[i].isspace():i+=1
        if text[i]!=':':raise ValueError('Malformed envelope')
        i+=1
        while text[i].isspace():i+=1
        start=i;_,i=dec.raw_decode(text,i)
        if key=='payload':return text[start:i].encode('utf-8')

def read_capture(path,allow_legacy=False):
    raw=Path(path).read_bytes();d=loads(raw)
    if not isinstance(d,dict):raise ValueError('Invalid envelope')
    schema=d.get('schema')
    broad=schema==SCHEMA_BROAD
    legacy=schema=='lilyange-auth-capture-v1'
    if schema not in (SCHEMA, SCHEMA_BROAD) and not (legacy and allow_legacy):
        raise ValueError('Unsupported capture schema; legacy requires explicit migration')
    if d.get('source_tier')!=TIER:raise ValueError('Invalid source tier')
    expected=d.get('sanitized_sha256','')
    if not re.fullmatch('[0-9a-f]{64}',expected) or digest(payload_slice(raw))!=expected:raise ValueError('Payload SHA-256 mismatch/missing')

    if broad:
        ep=d.get('endpoint','')
        payload=validate_broad_payload(ep,d.get('payload'))
        sel=d.get('selectors',{})
        if not isinstance(sel,dict):raise ValueError('Missing selectors')
        clean_sel=broad_selectors(form=sel)
        return {'endpoint':ep,'selectors':clean_sel,'payload':payload,'input_sha256':digest(raw),
                'legacy_projected':False,'broad':True,'captured_at_utc':d.get('captured_at_utc')}

    if not legacy:
        allowed={'schema','source_tier','capture_source','policy_sha256','endpoint','selectors','captured_at_utc','sanitized_sha256','payload'}
        if set(d)-allowed or d.get('policy_sha256')!=POLICY_HASH:raise ValueError('Unknown envelope field or capture policy')
        if not isinstance(d.get('selectors'),dict):raise ValueError('Missing selectors')
        if selectors(form=d['selectors'])!=d['selectors']:raise ValueError('Unapproved selector')
    payload=validate_payload(d.get('endpoint'),d.get('payload'),strict=not legacy)
    return {'endpoint':d['endpoint'],'selectors':selectors(form=d.get('selectors',{}) if not legacy else {k:v for k,v in d.get('safe_query',{}).items() if k!='os'}),
            'payload':payload,'input_sha256':digest(raw),'legacy_projected':legacy,'broad':False,'captured_at_utc':d.get('captured_at_utc')}

def envelope(endpoint,payload,selected=None,captured_at=None):
    validate_payload(endpoint,payload)
    raw=compact(payload)
    return {'schema':SCHEMA,'source_tier':TIER,'capture_source':'offline_import_v0.2.0','policy_sha256':POLICY_HASH,
            'endpoint':endpoint,'selectors':selected or {},'captured_at_utc':captured_at,'sanitized_sha256':digest(raw),'payload':payload}

def envelope_broad(endpoint,payload,selected=None,captured_at=None):
    validate_broad_payload(endpoint,payload)
    raw=compact(payload)
    return {'schema':SCHEMA_BROAD,'source_tier':TIER,'capture_source':'offline_import_v0.3.0_broad','policy_sha256':POLICY_HASH,
            'capture_mode':'broad','endpoint':endpoint,'selectors':selected or {},'captured_at_utc':captured_at,'sanitized_sha256':digest(raw),'payload':payload}
