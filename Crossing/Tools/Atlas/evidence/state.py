"""Small, disposable view of the live ledger. No verdicts originate here."""
from pathlib import Path
import json
import os
import tempfile


def snapshot(root, contract, report):
    brief = root / 'focus.json'
    focus = json.loads(brief.read_text()) if brief.exists() else {}
    checks = report['states']
    deps = report.get('dependencies', {}).get('checks', {})
    return dict(asset=report['asset'], label=report['label'], revision=report['revision'],
                status=report['status'], objective=focus.get('objective',contract['purpose']),
                owner=focus.get('owner',contract['author']),
                protected=list(dict.fromkeys(contract.get('protected_properties',[])+focus.get('protected',[]))),
                reviewed_revision=focus.get('reviewed_revision'),
                visual_verdict=focus.get('visual_verdict','unverified'),
                review_scope=focus.get('scope'), review_run=focus.get('run'),
                confirmed=focus.get('confirmed',[]), issues=focus.get('issues',[]),
                open_defects=report['open_defects'], dependencies=deps,
                geometry=report.get('geometry',{}), geometry_holds=report.get('geometry_holds',[]),
                verified=[k for k,v in checks.items() if v=='pass'],
                pending={k:v for k,v in checks.items() if v!='pass'},
                next_action=focus.get('next_action') or report['next'] or
                    next(iter(report['decisions']),None), next_check=report['next'],
                decision_source=focus.get('review'))


def save(root, current):
    target=root/'state.json'
    content=json.dumps(current,indent=2,ensure_ascii=False)+'\n'
    if target.exists() and target.read_text()==content:
        return
    with tempfile.NamedTemporaryFile(mode='w',dir=root,delete=False) as tmp:
        tmp.write(content)
    os.replace(tmp.name,target)
