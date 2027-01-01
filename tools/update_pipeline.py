"""Stage reuse/build changes and a unique translation queue; apply locally, never push."""
import argparse
from collections import Counter
from pathlib import Path
import shutil
import subprocess
import sys
import os
import lily_cdn as c

TREES = ('authoring', 'bindings', 'catalog', 'policy', 'review', 'translations', 'fonts')

def inventory(root):
    files = [root/'manifest.json']
    for tree in TREES:
        files.extend(p for p in (root/tree).rglob('*') if p.is_file())
    return {p.relative_to(root).as_posix(): c.digest(p.read_bytes()) for p in files if p.is_file()}

def queue(root, delta, out):
    """Keep all route contexts, but request translation only once per exact source."""
    from crawler.field_policy import quarantine, needs_source_check
    registry=c.ReviewIndex(root)
    terms=c.ko_terms.Terms(root)
    terms.export(out)
    frozen=root/'policy/HOLD_POLICY_FROZEN.md'
    if frozen.is_file():
        shutil.copyfile(frozen,out/frozen.name)
    groups = {}; counts = Counter()
    unapproved = []
    observed = root/'policy/observed_text_fields.json'
    recognized = {(x['endpoint'],c.norm(x['path'])) for x in c.read(observed)['fields']} if observed.exists() else set()
    dispositions = {}; scenario_dispositions = {}
    policy = root/'review/asset_dispositions.json'
    if policy.exists():
        for item in c.read(policy)['units']:
            for sha in item['source_sha256s']: dispositions[sha] = item['disposition']
        scenario_dispositions = {(x['script'],x['key'],x['source_sha256']):x['disposition']
                                for x in c.read(policy).get('scenario_positions',[])}
    path = delta/'remaining_pending.jsonl'
    for row in c.rows(path) if path.exists() else []:
        sha = row['source_sha256']; reason = row['reason']
        exclusion = registry.reason(sha)
        if exclusion:
            reason = exclusion
        elif sha in dispositions and dispositions[sha]!='resolved_existing_translation':
            reason = dispositions[sha]
        if reason=='new_schema' and row.get('endpoint'):
            ep=row['endpoint']; field=c.norm(row.get('path',''))
            issue=quarantine(ep,field,row['source_jp'])
            if issue:
                counts[issue]+=1
                continue
            if (ep,field) not in recognized:
                typed=not needs_source_check(field)
                row=dict(row,requires_route_review=True,auto_publish=False)
                unapproved.append(dict(endpoint=ep,path=field,source_sha256=sha,
                    route_status='unapproved',auto_publish=False,
                    requires_source_type_review=not typed))
                if not typed:
                    counts['source_type_review']+=1
                    continue
        counts[reason] += 1
        group = groups.setdefault(sha, {'source_sha256': sha, 'source_jp': row['source_jp'],
            'requires_translation_review': False,
            'reasons': [], 'contexts': []})
        parked = reason in ('needs_formula_evidence', 'parked_placeholder',
                            'parked_test_named_script', 'reference_archive',
                            'community_reference', 'withheld_source', 'reference_only')
        group['requires_translation_review'] |= bool(row.get('requires_translation_review', False)) and not parked
        if row.get('requires_route_review'):
            group.update(requires_route_review=True,auto_publish=False)
        if reason not in group['reasons']: group['reasons'].append(reason)
        group['contexts'].append({k:v for k,v in row.items() if k not in ('source_jp','source_sha256')})
    values = sorted(groups.values(), key=lambda x:x['source_sha256'])
    for row in values:
        if row['requires_translation_review']:
            row['term_hints']=terms.hints(row['source_jp'])
    c.jsonlines(out/'pending_sources.jsonl', values)
    c.jsonlines(out/'pending_routes.jsonl', unapproved)
    c.jsonlines(out/'translation_queue.jsonl', [x for x in values if x['requires_translation_review']])
    scenario = delta/'scenario_pending.jsonl'
    scenarios=list(c.rows(scenario)) if scenario.exists() else []
    for row in scenarios:
        row['disposition']=scenario_dispositions.get((row['script'],row['key'],row['source_sha256']),'needs_position_review')
    c.jsonlines(out/'scenario_review.jsonl',scenarios)
    return {'review':registry.counts, 'unique_pending_sources':len(values), 'translation_units':sum(x['requires_translation_review'] for x in values),
            'unapproved_paths':len({(x['endpoint'],x['path']) for x in unapproved}),
            'scenario_positions':len(scenarios),
            'scenario_dispositions':dict(Counter(x['disposition'] for x in scenarios)),
            'pending_route_reasons':dict(counts)}

def prepare(root, out, master=None, captures=None, gacha_captures=None, shop_before=None, shop_after=None):
    root=root.resolve();out=out.resolve()
    if out==root or out.is_relative_to(root): raise ValueError('Run directory must be outside the checkout')
    if out.exists(): raise ValueError('Use a new run directory')
    out.mkdir(parents=True); baseline=inventory(root);candidate=out/'candidate';candidate.mkdir()
    for tree in TREES:
        if (root/tree).exists():shutil.copytree(root/tree,candidate/tree)
    if (root/'manifest.json').exists():shutil.copyfile(root/'manifest.json',candidate/'manifest.json')
    delta=out/'delta'
    if master or captures:
        command=[sys.executable,str(Path(__file__).parent/'crawler/export_authoring_delta.py'),
                 '--root',str(candidate),'--out',str(delta),'--apply-reuse']
        command += ['--master',str(master.resolve())] if master else ['--capture-dir',str(captures.resolve())]
        subprocess.run(command,check=True)
    summary=queue(candidate,delta,out)
    build=out/'cdn'
    dirs = list(dict.fromkeys(list(gacha_captures or []) + ([captures] if captures else [])))
    for folder in gacha_captures or []:
        if not (folder/'gacha_gpu.json').is_file():
            raise FileNotFoundError(folder/'gacha_gpu.json')
    if any((d/'gacha_gpu.json').is_file() for d in dirs):
        # The newest index may have no receipt yet. Binding and review need the same inputs.
        preview=c.build_with_gacha(candidate,build,dirs,allow_pending_home=True)
        summary['gpu_bound']=preview['gpu_bound']
    else:
        preview=c.compile_cdn(candidate,build,allow_pending_home=True)
    summary['home_gaps']=preview.get('home_gaps',[])
    from crawler import gacha_layers
    # A ready/Images handoff may include alternates absent from the GPU file.
    evidence = [c.read(d/'gacha_layers.json') for d in (gacha_captures or [])
                if (d/'gacha_layers.json').is_file()]
    summary['gacha_layers'] = gacha_layers.audit(candidate, out, dirs)
    if summary['gacha_layers']['slots'] or gacha_captures:
        evidence.append(c.read(out/'gacha_layers.json'))
    c.write(out/'gacha_inputs.json',evidence)
    try:
        summary['gacha_reviewed']=gacha_layers.require(candidate,build,evidence)
    except ValueError as error:
        summary['gacha_blocker']=str(error)
    from crawler import home_ads
    summary['home_ads'] = home_ads.audit(candidate, out, home_ads.project(dirs))
    from crawler import shop_tiles
    summary['shop_tiles'] = shop_tiles.audit(candidate, out, shop_tiles.project(dirs, shop_before, shop_after))
    # Generated output wins over the candidate's old runtime files.
    desired=inventory(candidate);paths={rel:candidate/rel for rel in desired}
    for p in build.rglob('*'):
        if p.is_file():
            rel=p.relative_to(build).as_posix();desired[rel]=c.digest(p.read_bytes());paths[rel]=p
    changes=[{'path':rel,'before':baseline.get(rel),'after':sha,
              'artifact':paths[rel].relative_to(out).as_posix()} for rel,sha in desired.items() if baseline.get(rel)!=sha]
    # Detect concurrent edits during the potentially long import/build.
    if inventory(root)!=baseline:raise ValueError('Checkout changed during preparation; prepare again')
    plan={'schema':1,'root':str(root),'baseline':baseline,'changes':changes,'summary':summary,
          'gacha_inputs':c.digest((out/'gacha_inputs.json').read_bytes()),
          'network_actions':False,'git_push':False}
    c.write(out/'plan.json',plan)
    c.write(out/'report.json',{'status':'PREPARED','changed_files':len(changes),**summary})
    return {'status':'PREPARED','changed_files':len(changes),**summary}

def apply(run):
    run=run.resolve();plan=c.read(run/'plan.json');root=Path(plan['root']).resolve()
    if inventory(root)!=plan['baseline']:raise ValueError('Checkout changed since preparation; prepare again')
    if 'gacha_inputs' in plan or 'review/gacha_labels.json' in plan['baseline']:
        from crawler import gacha_layers
        inputs=run/'gacha_inputs.json'
        if not inputs.is_file() or c.digest(inputs.read_bytes())!=plan.get('gacha_inputs'):
            raise ValueError('Gacha evidence missing or changed; prepare again')
        gacha_layers.require(root,run/'cdn',c.read(inputs))
    changes=sorted(plan['changes'],key=lambda x:(x['path']=='manifest.json',x['path']))
    for item in changes:
        target=c.safe(root,item['path']);source=c.safe(run,item['artifact'])
        if item['path']!='manifest.json' and Path(item['path']).parts[0] not in TREES:
            raise ValueError('Unsupported destination')
        if c.digest(source.read_bytes())!=item['after']:raise ValueError('Prepared artifact changed; prepare again')
        if plan['baseline'].get(item['path'])!=item['before']:raise ValueError('Invalid baseline')
    backup=run/'backup'
    if backup.exists():raise ValueError('This run was already applied or attempted')
    backup.mkdir();written=[]
    try:
        for item in changes:
            rel=item['path'];target=c.safe(root,rel);source=c.safe(run,item['artifact'])
            if target.exists():
                saved=backup/rel;saved.parent.mkdir(parents=True,exist_ok=True);shutil.copyfile(target,saved)
            target.parent.mkdir(parents=True,exist_ok=True)
            temp=target.with_name(target.name+'.update-tmp')
            try:
                shutil.copyfile(source,temp);os.replace(temp,target)
            finally:
                if temp.exists():temp.unlink()
            written.append(rel)
    except Exception:
        for rel in reversed(written):
            target=c.safe(root,rel);saved=backup/rel
            if saved.exists():shutil.copyfile(saved,target)
            else:target.unlink()
        raise
    result={'status':'APPLIED','changed_files':len(changes),'backup':str(backup),'git_push':False}
    c.write(run/'applied.json',result);return result

def main():
    parser=argparse.ArgumentParser(description=__doc__);sub=parser.add_subparsers(dest='command',required=True)
    p=sub.add_parser('prepare');p.add_argument('--root',type=Path,default=Path(__file__).resolve().parents[1]);p.add_argument('--out',type=Path,required=True)
    src=p.add_mutually_exclusive_group();src.add_argument('--master',type=Path);src.add_argument('--capture-dir',type=Path)
    p.add_argument('--gacha-captures',type=Path,action='append',help='Additional GPU-only capture or ready/Images directory')
    p.add_argument('--shop-before',type=Path,help='mshop directory before visiting the limited-time tab')
    p.add_argument('--shop-after',type=Path,help='mshop directory after the tiles load')
    p=sub.add_parser('apply');p.add_argument('--run',type=Path,required=True)
    a=parser.parse_args();print(prepare(a.root,a.out,a.master,a.capture_dir,a.gacha_captures,
                                       a.shop_before,a.shop_after) if a.command=='prepare' else apply(a.run))

if __name__=='__main__':main()
