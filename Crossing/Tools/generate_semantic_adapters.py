"""Compile the single typed preparation-operation catalogue into C# adapters.

No user paths, state blobs, reflection, dynamic code, arbitrary object codecs,
or implicit helper admission. Source edits require an exact compiler anchor.
"""
from __future__ import annotations
from pathlib import Path
from difflib import unified_diff
from hashlib import sha256
from collections import defaultdict
import argparse,re,sys
from convert_preparation import strict_json
IDENT=re.compile(r'[A-Za-z_]\w*\Z')
TYPES={'int','bool','int[]','Hull','global::Crossing.Hull','PreparationShoreSite','PreparationWoodlandFace?'}
RULES={'seat','enum','positive','nonnegative','one-or-two','ids','nonempty-ids','length-of','nonnull'}
KINDS={'void','id','ids','site','tuple-ids'}
def digest(s):return sha256(s.encode()).hexdigest()
def once(s,a,b):
 if s.count(a)!=1:raise ValueError('Nonunique exact source anchor: '+a[:70])
 return s.replace(a,b,1)
def load(path):
 doc=strict_json(path.read_text(encoding='utf-8'))
 if (not isinstance(doc,dict) or set(doc)!={'schema','operations'} or
     type(doc['schema']) is not int or doc['schema']!=1 or not isinstance(doc['operations'],list)):
  raise ValueError('Unknown catalogue schema')
 ops=doc['operations']
 for key in ('helper','record','tag'):
  if len({r[key] for r in ops})!=len(ops):raise ValueError('Repeated operation identity')
 for r in ops:
  if not IDENT.fullmatch(r['helper']) or not IDENT.fullmatch(r['record']) or not re.fullmatch(r'[a-z][a-z0-9-]*',r['tag']):raise ValueError('Invalid operation identity')
  fields={f['name']:f['type'] for f in r['fields']}
  if len(fields)!=len(r['fields']) or any(not IDENT.fullmatch(k) or v not in TYPES for k,v in fields.items()):raise ValueError('Invalid typed operation fields')
  sig=r['signature'];params=sig['parameters']
  if not sig['path'].startswith('Crossing/Tests/') or '..' in Path(sig['path']).parts or not re.fullmatch(r'[0-9a-f]{64}',sig['anchorSha256']):raise ValueError('Invalid compiler source owner')
  if len(params)!=len(r['arguments']):raise ValueError('Compiler argument count differs')
  used=[]
  for p,a in zip(params,r['arguments'],strict=True):
   if not IDENT.fullmatch(p['name']):raise ValueError('Invalid compiler parameter')
   if set(a)=={'field'}:
    f=a['field']
    if f not in fields:raise ValueError('Missing scalar operation field')
    if fields[f].removeprefix('global::Crossing.')!=p['type'].removeprefix('global::Crossing.'):raise ValueError('Scalar compiler type differs')
    used.append(f)
   elif set(a)=={'tuple'}:
    if len(a['tuple'])!=2 or not re.fullmatch(r'\(int \w+, int \w+\)',p['type']) or any(fields.get(f)!='int' for f in a['tuple']):raise ValueError('Unsupported tuple parameter')
    used+=a['tuple']
   elif a=={'nullOnly':True}:
    if not p['type'].startswith('global::System.Func<'):raise ValueError('Not a nullable delegate shape')
   elif set(a)=={'codec','field'}:
    f=a['field']; codec=a['codec'];expected={'shore-site':('PreparationShoreSite','global::Crossing.ShoreSite'),'woodland-face':('PreparationWoodlandFace?','global::Crossing.Duel.WoodlandFace?')}.get(codec)
    if expected!=(fields.get(f),p['type']):raise ValueError('Invalid immutable value codec')
    used.append(f)
   else:raise ValueError('Unknown argument mode')
  rr=r['returns'];kind=rr['kind'];rf=rr['fields']
  if kind not in KINDS:raise ValueError('Unknown result mode')
  shape={'void':('void',0),'id':('int',1),'ids':('int[]',1),'site':('global::Crossing.RidgeSite',10),'tuple-ids':(None,4)}[kind]
  if len(rf)!=shape[1] or shape[0] and sig['returnType']!=shape[0]:raise ValueError('Compiler result type differs')
  if kind=='tuple-ids' and sig['returnType']!='(int Hidden, int Emitter, int Eye, int Guard)':raise ValueError('Unknown ID tuple shape')
  if kind=='ids' and fields.get(rf[0])!='int[]' or kind in ('id','tuple-ids') and any(fields.get(f)!='int' for f in rf):raise ValueError('Invalid result field types')
  if len(set(used+rf))!=len(used+rf) or set(used+rf)!=set(fields):raise ValueError('Duplicate or unused operation field')
  for guard in r['guards']:
   if guard['field'] not in fields or guard['rule'] not in RULES or guard['rule']=='length-of' and fields.get(guard.get('other'))!='int':raise ValueError('Invalid typed guard')
  if r['status'] not in ('existing','new'):raise ValueError('Unknown operation status')
 return ops
def guard(g):
 f='op.'+g['field'];rule=g['rule']
 return {'seat':f'(uint){f} < (uint)seats','enum':f'Enum.IsDefined({f})','positive':f'{f} > 0','nonnegative':f'{f} >= 0','one-or-two':f'{f} is 1 or 2','ids':f'ValidActorIds({f}, false)','nonempty-ids':f'ValidActorIds({f}, true)','length-of':f'{f} != null && {f}.Length == op.'+g.get('other',''),'nonnull':f'{f} != null'}[rule]
def replay_argument(a):
 if 'field'in a and 'codec' not in a:return 'op.'+a['field']
 if 'tuple'in a:return '('+', '.join('op.'+f for f in a['tuple'])+')'
 if a.get('nullOnly'):return 'null'
 if a['codec']=='shore-site':return 'op.'+a['field']+'.Restore(game.Scale)'
 if a['codec']=='woodland-face':return 'op.'+a['field']+'?.Restore()'
 raise ValueError('Unknown replay argument')
def runtime(ops):
 s='''// Generated from Crossing/Tools/preparation_operations.json; do not edit.
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Serialization;
using System.Linq;

namespace Crossing
{
    internal sealed partial class Scenario
    {
        [JsonPolymorphic(TypeDiscriminatorPropertyName = "$op", IgnoreUnrecognizedTypeDiscriminators = false)]
        [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
'''
 s+=''.join(f'        [JsonDerivedType(typeof({r["record"]}), "{r["tag"]}")]\n' for r in ops)
 s+='        internal abstract record PreparationOperation(int Tick, int InputIndex, string FixtureSha256);\n\n'
 for r in ops:
  fs=', '.join(f'{f["type"]} {f["name"]}' for f in r['fields'])
  s+='        [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]\n'
  s+=f'        internal sealed record {r["record"]}(int Tick, int InputIndex, string FixtureSha256'+(',\n            '+fs if fs else '')+') : PreparationOperation(Tick, InputIndex, FixtureSha256);\n\n'
 s+='''        // These codecs are explicit immutable geometry values, never
        // object-graph serialization. The game owns the scale authority.
        [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
        internal sealed record PreparationShoreSite(int X, int Y, int DX, int DY, int Region, int Heading)
        {
            internal static PreparationShoreSite From(ShoreSite site,RidgeScaleSnapshot scale)
            {
                if (site.Scale.PhysicalRevision != scale.PhysicalRevision)
                    throw new InvalidDataException("Changed semantic shore scale authority.");
                return new(site.X,site.Y,site.DX,site.DY,site.Region,site.Heading);
            }
            internal ShoreSite Restore(RidgeScaleSnapshot scale) =>
                new ShoreSite(X,Y,DX,DY,Region,Heading,scale);
        }

        [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
        internal sealed record PreparationWoodlandFace(int Id,int X,int Y,int Normal,int Tangent,bool AlongY)
        {
            internal static PreparationWoodlandFace? From(Duel.WoodlandFace? source)
            {
                if (!source.HasValue) return null;
                var face=source.Value;
                var origin=face.At(0);
                var normal=face.Bearing(1,0);
                var tangent=face.Bearing(0,1);
                bool alongY=normal.Y!=0;
                return new(face.Id,origin.X,origin.Y,alongY?normal.Y:normal.X,alongY?tangent.X:tangent.Y,alongY);
            }
            internal Duel.WoodlandFace Restore() => new Duel.WoodlandFace(Id,X,Y,Normal,Tangent,AlongY);
        }

        internal static partial class SemanticSetup
        {
            private static bool ValidActorIds(int[]? ids,bool nonempty)
            {
                if (ids==null || nonempty && ids.Length==0) return false;
                var distinct=new HashSet<int>();
                foreach(int id in ids) if(id<=0 || !distinct.Add(id)) return false;
                return true;
            }

            private static void ValidatePayload(PreparationOperation operation,int seats)
            {
                switch(operation)
                {
'''
 for r in ops:
  conditions=' && '.join(guard(g) for g in r['guards'])
  s+=f'                    case {r["record"]}'+(' op when '+conditions if conditions else '')+':\n                        return;\n'
 s+='''                    default: throw new InvalidDataException("Unsupported semantic fixture operation.");
                }
            }

            private static void ReplayPayload(Duel game,PreparationOperation operation)
            {
                switch(operation)
                {
'''
 for r in ops:
  call='game.'+r['helper']+'('+', '.join(replay_argument(a) for a in r['arguments'])+')';rr=r['returns'];k=rr['kind'];fs=rr['fields'];s+=f'                    case {r["record"]} op:\n'
  if k=='void':s+=f'                        {call};\n'
  elif k=='id':s+=f'                        if ({call} != op.{fs[0]})\n                            throw new InvalidDataException("Changed semantic placement actor identity.");\n'
  elif k=='ids':s+=f'                        if (!{call}.SequenceEqual(op.{fs[0]}))\n                            throw new InvalidDataException("Changed semantic placement actor identities.");\n'
  elif k=='tuple-ids':s+=f'                        if ({call} != ('+', '.join('op.'+f for f in fs)+'))\n                            throw new InvalidDataException("Changed semantic placement actor tuple.");\n'
  elif k=='site':
   s+=f'                    {{\n                        var actual={call};\n                        if (actual.Scale.PhysicalRevision!=game.Scale.PhysicalRevision ||\n                            '+ ' ||\n                            '.join('actual.'+f.removeprefix('Result')+'!=op.'+f for f in fs)+')\n                            throw new InvalidDataException("Changed semantic placement site.");\n                        break;\n                    }\n'
   continue
  s+='                        break;\n'
 return s+'''                    default: throw new InvalidDataException("Unsupported semantic fixture operation.");
                }
            }
        }
    }
}
'''
def capture_values(r):
 values={};params=r['signature']['parameters']
 for p,a in zip(params,r['arguments'],strict=True):
  n=p['name']
  if 'codec'in a:values[a['field']]=('Scenario.PreparationShoreSite.From('+n+',Scale)' if a['codec']=='shore-site' else 'Scenario.PreparationWoodlandFace.From('+n+')')
  elif 'field'in a:values[a['field']]=n
  elif 'tuple'in a:
   for field,member in zip(a['tuple'],re.findall(r'int (\w+)',p['type']),strict=True):values[field]=n+'.'+member
 rr=r['returns'];fs=rr['fields'];k=rr['kind']
 if k=='id':values[fs[0]]='__semanticResult'
 elif k=='ids':values[fs[0]]='(int[])__semanticResult.Clone()'
 elif k=='tuple-ids':
  for f in fs:values[f]='__semanticResult.'+f
 elif k=='site':
  for f in fs:values[f]='__semanticResult.'+f.removeprefix('Result')
 return [values[f['name']] for f in r['fields']]
def wrapper(s,r,mask,close):
 sig=r['signature'];name=r['helper'];masked=mask(s)
 # Exact declaration from compiler SHA, including multiline signatures.
 candidates=list(re.finditer(r'\binternal\s+[^;{}\n]+?\b'+name+r'\s*\(',masked))
 if len(candidates)!=1:raise ValueError('Ambiguous helper declaration: '+name)
 a=candidates[0];end_params=close(masked,a.end(),'(',')');assert end_params
 tail=re.match(r'\s*\{',masked[end_params:]);assert tail
 begin=end_params+tail.end();end=close(masked,begin,'{','}');assert end
 old=s[a.start():end];signature=s[a.start():end_params]
 if digest(old)!=sig['anchorSha256']:raise ValueError('Changed compiler helper body: '+name)
 body=masked[begin:end-1]
 if len(re.findall(r'\bnew\s+Scenario\.Edit\s*\(this\)',body))!=1 or not re.search(r'\busing\s+var\s+\w+\s*=\s*new\s+Scenario\.Edit\s*\(this\)',body):raise ValueError('Missing scoped edit: '+name)
 if re.search(r'\b(?:Step|Advance|Until)\s*\(',body):raise ValueError('Clock-changing semantic helper: '+name)
 if re.search(r'\b'+re.escape(name)+r'\s*\(',body):raise ValueError('Recursive semantic helper: '+name)
 if r['returns']['kind']!='void' and re.search(r'\breturn\s+-?\d+\s*;',body):raise ValueError('Literal is not an observed semantic identity: '+name)
 core=name+'SemanticCore';assert core not in s
 indent=s[s.rfind('\n',0,a.start())+1:a.start()];inner=indent+'    ';params=[p['name'] for p in sig['parameters']]
 args=', '.join(params);capture='Scenario.SemanticSetup.Before(this)'
 for p,g in zip(sig['parameters'],r['arguments'],strict=True):
  if g.get('nullOnly'):capture=p['name']+' == null ? '+capture+' : null'
 out=signature+'\n'+indent+'{\n'+inner+'var __semanticPoint = '+capture+';\n'
 result=r['returns']['kind']!='void'
 out+=inner+('var __semanticResult = ' if result else '')+core+'('+args+');\n'
 out+=inner+'if (__semanticPoint != null)\n'+inner+'    Scenario.SemanticSetup.RecordGenerated(__semanticPoint, this, (tick, cursor, sha) =>\n'+inner+'        new Scenario.'+r['record']+'(tick, cursor, sha'+(', '+', '.join(capture_values(r)) if r['fields'] else '')+'));\n'
 if result:out+=inner+'return __semanticResult;\n'
 out+=indent+'}\n\n'+indent
 core_sig=signature.replace('internal','private',1);core_sig=once(core_sig,name,core)
 return once(s,old,out+core_sig+s[end_params:end])
def replace_core(s):
 start=s.index('        [JsonPolymorphic(TypeDiscriminatorPropertyName = "$op"');end=s.index('        // Test-only semantic fixture operations.',start)
 s=s[:start]+s[end:];s=once(s,'internal static class SemanticSetup','internal static partial class SemanticSetup')
 for call in ('ValidatePayload(operation,seats);','ReplayPayload(game,operation);'):
  a=s.index('                switch (operation)\n                {');b=s.index('                    default:',a);end=s.index('                }',b)+len('                }')
  s=s[:a]+'                '+call+s[end:]
 return s
def verify_generated_wrapper(s,r,mask,close):
 name=r['helper'];core=name+"SemanticCore";masked=mask(s)
 def bounds(declaration,name):
  matches=list(re.finditer(r'\b'+declaration+r'\s+[^;{}\n]+?\b'+name+r'\s*\(',masked))
  if len(matches)!=1:raise ValueError("Missing/ambiguous generated helper: "+name)
  m=matches[0];params=close(masked,m.end(),"(",")")
  if params is None:raise ValueError("Unclosed helper signature")
  tail=re.match(r'\s*\{',masked[params:])
  if not tail:raise ValueError("Missing helper body")
  end=close(masked,params+tail.end(),"{","}")
  if end is None:raise ValueError("Unclosed helper body")
  return m.start(),params,end
 outer,_,outer_end=bounds("internal",name)
 core_start,core_params,core_end=bounds("private",core)
 if outer_end>core_start or s[outer_end:core_start].strip():raise ValueError("Unrelated source between generated helper and core")
 signature=s[core_start:core_params].replace("private","internal",1)
 signature=once(signature,core,name)
 original=signature+s[core_params:core_end]
 original_source=s[:outer]+original+s[core_end:]
 if wrapper(original_source,r,mask,close)!=s:raise ValueError("Generated helper differs from catalogue: "+name)
def changes(root,catalog,ops):
 sys.path.insert(0,str(root/"Crossing/Tools"))
 from preparation_source import mask_source,close
 out={}; groups=defaultdict(list)
 for r in ops:
  if r["status"]=="new":groups[r["signature"]["path"]].append(r)
 for path,rows in groups.items():
  old=(root/path).read_text();new=old
  for r in rows:
   if r["helper"]+"SemanticCore" in new:verify_generated_wrapper(new,r,mask_source,close)
   else:new=wrapper(new,r,mask_source,close)
  if old!=new:out[path]=(old,new)
 path="Crossing/Tests/ScenarioSemanticSetup.cs";old=(root/path).read_text()
 if "internal static partial class SemanticSetup" in old:
  if "ValidatePayload(operation,seats);" not in old or "ReplayPayload(game,operation);" not in old:raise ValueError("Semantic core lost generated dispatch")
 else:out[path]=(old,replace_core(old))
 for path,new in (("Crossing/Tests/ScenarioPreparationOperationCatalogue.g.cs",runtime(ops)),("Crossing/Tools/preparation_operations.json",catalog.read_text())):
  file=root/path;old=file.read_text() if file.exists() else ""
  if old!=new:out[path]=(old,new)
 return out
def main():
 p=argparse.ArgumentParser(description=__doc__);p.add_argument('root',type=Path);p.add_argument('catalog',type=Path);p.add_argument('--output',type=Path);p.add_argument('--check',action='store_true');a=p.parse_args();ops=load(a.catalog)
 out=changes(a.root,a.catalog,ops)
 if a.check:
  if out:raise SystemExit('Generated operation catalogue differs; regenerate it.')
  return
 patch=''.join(f'diff --git a/{path} b/{path}\n'+('new file mode 100644\n' if not old else '')+''.join(unified_diff(old.splitlines(True),new.splitlines(True),fromfile='a/'+path if old else '/dev/null',tofile='b/'+path)) for path,(old,new) in out.items())
 if a.output:a.output.open('x').write(patch)
 else:print(patch,end='')
if __name__=='__main__':main()
