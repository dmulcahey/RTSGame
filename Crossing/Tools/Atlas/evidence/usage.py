"""Sum token counters from one explicit root and its recorded worker tree."""
import argparse
from collections import Counter, defaultdict
from datetime import datetime, timezone
import json
from pathlib import Path
import re
from uuid import UUID


def instant(s):
    dt=datetime.fromisoformat(s.replace("Z","+00:00"))
    if dt.utcoffset() is None:
        raise ValueError("timestamps require a time zone")
    return dt.astimezone(timezone.utc)


def sessions(directory, root):
    # Inspect only the metadata header during discovery. Never parse messages.
    rows={}
    for path in directory.glob("*.jsonl"):
        with path.open("rb") as f:
            header=f.readline()
        if b'"session_meta"' not in header[:128]:
            continue
        meta=json.loads(header)
        if meta["type"]!="session_meta":
            continue
        m=meta["payload"]
        key=m["id"]
        source=m.get("source")
        spawn=source.get("subagent",{}).get("thread_spawn") if isinstance(source,dict) and isinstance(source.get("subagent"),dict) else None
        if key!=root and not spawn:
            continue
        parent=m.get("parent_thread_id") or (spawn or {}).get("parent_thread_id")
        if spawn and spawn.get("parent_thread_id")!=parent:
            continue
        name="root" if key==root else m.get("agent_path") or spawn.get("agent_path")
        if not name or not re.fullmatch(r"(?:/root/)?[a-zA-Z0-9_/-]+",name):
            name="unknown"
        if key in rows:
            raise ValueError("duplicate session header")
        rows[key]=(parent,name,instant(meta["timestamp"]),path)
    if root not in rows:
        raise ValueError("missing root session")
    active={root}
    while True:
        included=active | {k for k,(parent,*_) in rows.items() if parent in active}
        if included==active:
            return [rows[k][1:] for k in sorted(active)]
        active=included


def events(path, start, end, quality):
    keys=("input_tokens","cached_input_tokens","output_tokens")
    prior=(0,0,0)
    prev_input=None
    with path.open("rb") as f:
        for line in f:
            if b'"event_msg"' not in line[:100] or b'"token_count"' not in line[:160]:
                continue
            if not line.endswith(b"\n"):
                quality["partial_records"]+=1
                continue
            row=json.loads(line)
            if row["type"]!="event_msg" or row["payload"].get("type")!="token_count":
                continue
            t=instant(row["timestamp"])
            if t>=end:
                continue
            info=row["payload"].get("info") or {}
            totals=info.get("total_token_usage")
            if not totals:
                if t>=start: quality["missing_totals"]+=1
                continue
            values=tuple(totals[k] for k in keys)
            inp,cached,out=(v-p for v,p in zip(values,prior))
            if min(inp,cached,out)<0 or cached>inp:
                raise ValueError("nonmonotone or invalid cumulative counters")
            prior=values
            if not inp+out:
                if t>=start: quality["duplicate_snapshots"]+=1
                continue
            last=info.get("last_token_usage",{})
            single=all(last.get(k)==v for k,v in zip(keys,(inp,cached,out)))
            if t>=start:
                counts=dict(input=inp,cached_input=cached,uncached_input=inp-cached,
                            generated_output=out,total=inp+out,batches=1,
                            over_100k_inputs=int(single and inp>100000),
                            over_100k_tokens=inp if single and inp>100000 else 0,
                            unknown_context_batches=int(not single),
                            repeated_input_proxy=min(prev_input,inp) if single and prev_input else 0)
                yield t,counts
            prev_input=inp if single else None


def report(mapping, *, since=None, until=None, directory=None):
    path=Path(mapping)
    spec=json.loads(path.read_text())
    root=str(UUID(spec["root"]))
    day=datetime.strptime(spec["day"],"%Y/%m/%d")
    directory=Path(directory) if directory else Path.home()/".codex/sessions"/day.strftime("%Y/%m/%d")
    start,end=instant(since or spec["since"]),instant(until or spec["until"])
    if end<=start:
        raise ValueError("invalid reporting interval")
    stages=sorted((instant(a),s) for a,s in spec["stages"])
    groups={k:defaultdict(Counter) for k in ("worker","category","stage","asset","stage_category","stage_asset")}
    quality=Counter()
    total=Counter()
    for name,created,log in sessions(directory,root):
        if created>=end:
            continue
        quality["sessions"]+=1
        if name not in groups["worker"]:
            groups["worker"][name]=Counter()
        policy=spec["workers"].get(name,["unknown","unknown"])
        seen=False
        for t,counts in events(log,start,end,quality):
            seen=True
            stage=next((s for date,s in reversed(stages) if date<=t),"unknown")
            category,asset=spec.get("overrides",{}).get(stage,{}).get(name,policy)
            total.update(counts)
            for axis,value in zip(groups,(name,category,stage,asset,stage+"/"+category,stage+"/"+asset)):
                groups[axis][value].update(counts)
        if not seen:
            quality["sessions_without_counters_in_window"]+=1
    accepted={}
    for level,records in spec.get("accepted",{}).items():
        assets=set()
        for item in records:
            if start<=instant(item["at"])<end:
                if not (path.parent/item["evidence"]).is_file():
                    raise ValueError("missing acceptance evidence")
                assets.add(item["asset"])
        accepted[level]=dict(assets=sorted(assets),count=len(assets),
                              portfolio_tokens_per_acceptance=total["total"]/len(assets) if assets else None)
    return dict(since=start.isoformat(),until=end.isoformat(),total=total,quality=quality,
                accepted=accepted,estimated_attribution=["category","stage","asset","stage_category","stage_asset"],
                **groups)


if __name__=="__main__":
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("mapping",type=Path)
    parser.add_argument("--since")
    parser.add_argument("--until")
    print(json.dumps(report(**vars(parser.parse_args())),sort_keys=True,indent=2))
