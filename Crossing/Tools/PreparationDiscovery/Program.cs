using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Xml.Linq;
using System.Text.Json;
using System.Security.Cryptography;
using System.Text;

static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
static string Type(ISymbol symbol) => symbol is ILocalSymbol local ? local.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) : "?";
static string Upper(string s) => char.ToUpperInvariant(s[0])+s[1..];
static string ScalarType(ITypeSymbol type) => type.SpecialType switch
{ SpecialType.System_Int32=>"int",SpecialType.System_Boolean=>"bool",_=>type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) };
static int Line(SyntaxNode node) => node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
static IMethodSymbol? Method(SemanticModel model, InvocationExpressionSyntax call) => model.GetSymbolInfo(call).Symbol as IMethodSymbol;
static bool IsSimple(ITypeSymbol type) => type.SpecialType is SpecialType.System_Int32 or SpecialType.System_Boolean || type.TypeKind == TypeKind.Enum ||
    type is INamedTypeSymbol named && named.IsTupleType && named.TupleElements.All(e => IsSimple(e.Type));
if(args.Length is <1 or >2) throw new ArgumentException("usage: Discovery <Crossing repository root>");
var root=Path.GetFullPath(args[0]); var tests=Path.Combine(root,"Crossing","Tests");
var sources = new SortedSet<string>(Directory.EnumerateFiles(tests,"*.cs"), StringComparer.Ordinal);
foreach(var attr in XDocument.Load(Path.Combine(tests,"CheckSources.props")).Descendants("Compile").Attributes("Include"))
{
    var p=Path.GetFullPath(Path.Combine(tests,attr.Value));
    if(Path.GetFileName(p).Contains('*')) foreach(var f in Directory.EnumerateFiles(Path.GetDirectoryName(p)!,Path.GetFileName(p))) sources.Add(f);
    else sources.Add(p);
}
var parse=new CSharpParseOptions(LanguageVersion.CSharp9,preprocessorSymbols:new[]{"CROSSING_CHECKS","NET","NET11_0","NETCOREAPP"});
var trees=sources.Select(f=> {
    string overlay=args.Length==2?Path.Combine(args[1],Path.GetRelativePath(root,f)):"";
    return CSharpSyntaxTree.ParseText(File.ReadAllText(File.Exists(overlay)?overlay:f),parse,path:f);
}).ToArray();
var refs=((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Where(p=>!p.Contains("Microsoft.CodeAnalysis")).Select(p=>MetadataReference.CreateFromFile(p));
var compilation=CSharpCompilation.Create("Crossing.Discovery",trees,refs,new CSharpCompilationOptions(OutputKind.ConsoleApplication,nullableContextOptions:NullableContextOptions.Enable));
var errors=compilation.GetDiagnostics().Where(d=>d.Severity==DiagnosticSeverity.Error).ToArray();
if(errors.Length!=0){foreach(var e in errors.Take(12)) Console.Error.WriteLine(e); throw new InvalidOperationException($"Compilation has {errors.Length} errors; no semantic claims.");}
// The runtime generated switches and compiler admission use one typed
// operation catalogue. A name without its exact resolved signature is
// never accepted, and a nullable delegate is admitted only as literal null.
using var catalogue=JsonDocument.Parse(File.ReadAllText(Path.Combine(root,"Crossing","Tools","preparation_operations.json")));
var operations=catalogue.RootElement.GetProperty("operations").EnumerateArray().ToDictionary(r=>r.GetProperty("helper").GetString()!,StringComparer.Ordinal);
bool SupportedMethod(IMethodSymbol? method)
{
    if(method==null || method.ContainingType.ToDisplayString()!="Crossing.Duel" ||
       !operations.TryGetValue(method.Name,out var row))return false;
    var signature=row.GetProperty("signature");
    var parameters=signature.GetProperty("parameters").EnumerateArray().ToArray();
    return method.ReturnType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)==signature.GetProperty("returnType").GetString()
        && parameters.Length==method.Parameters.Length
        && parameters.Zip(method.Parameters,(expected,actual)=>actual.RefKind==RefKind.None &&
            expected.GetProperty("name").GetString()==actual.Name &&
            expected.GetProperty("type").GetString()==actual.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)).All(same=>same);
}
bool SupportedCall(SemanticModel model,InvocationExpressionSyntax call)
{
    var method=Method(model,call);
    if(!SupportedMethod(method))return false;
    var row=operations[method!.Name];
    if(model.GetOperation(call) is not Microsoft.CodeAnalysis.Operations.IInvocationOperation invocation)return false;
    var args=row.GetProperty("arguments").EnumerateArray().ToArray();
    for(int i=0;i<args.Length;i++)
        if(args[i].TryGetProperty("nullOnly",out var flag) && flag.GetBoolean() &&
           !invocation.Arguments.Any(a=>a.Parameter?.Ordinal==i && a.Value.ConstantValue.HasValue && a.Value.ConstantValue.Value==null))
            return false;
    return true;
}
var duelType=compilation.GetTypeByMetadataName("Crossing.Duel") ?? throw new InvalidDataException("Missing operation owner.");
foreach(var row in operations)
    if(duelType.GetMembers(row.Key).OfType<IMethodSymbol>().Count(SupportedMethod)!=1)
        throw new InvalidDataException("Catalogue signature differs from compiled helper: "+row.Key);
string[] openings={"DeployedMatch","Match","ScaleBattle","Open"};
var all = new List<object>();
var markers = new List<object>();
var semanticHelpers = new List<object>();
var methodInventory = new List<object>();
var callers = new Dictionary<IMethodSymbol,List<object>>(SymbolEqualityComparer.Default);
foreach(var t in trees.Where(t=>Path.GetDirectoryName(t.FilePath)==tests))
{
    var m=compilation.GetSemanticModel(t);
    foreach(var call in t.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>())
    {
        var target=Method(m,call);
        if(target==null || target.ContainingType.ToDisplayString()!="Crossing.DuelChecks") continue;
        var owner=call.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault();
        if(owner==null)continue;
        var loops=call.Ancestors().OfType<ForEachStatementSyntax>().Select(l=>new {variable=l.Identifier.ValueText,domain=l.Expression.ToString()}).ToArray();
        var forLoops=call.Ancestors().OfType<ForStatementSyntax>().Select(l=>l.ToString().Split('{')[0]).ToArray();
        var callArgs=call.ArgumentList.Arguments.Select(a=>new {expression=a.Expression.ToString(),type=m.GetTypeInfo(a.Expression).Type?.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),symbol=m.GetSymbolInfo(a.Expression).Symbol?.ToDisplayString()});
        var context=owner.ToString();
        var item=new {path=Path.GetRelativePath(root,t.FilePath),owner=owner.Identifier.ValueText,line=Line(call),anchor=call.ToString(),anchorSha256=Hash(call.ToString()),ownerSha256=Hash(context),arguments=callArgs,loops,forLoops};
        if(!callers.TryGetValue(target,out var items))callers[target]=items=new List<object>();
        items.Add(item);
    }
}
foreach(var tree in trees.Where(t=>Path.GetDirectoryName(t.FilePath)==tests))
{
    var model=compilation.GetSemanticModel(tree); var text=tree.GetText();
    foreach(var method in tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>())
    {
        if(method.Body is {} operationBody && method.Modifiers.Any(SyntaxKind.InternalKeyword) &&
           !method.Modifiers.Any(SyntaxKind.StaticKeyword) && model.GetDeclaredSymbol(method) is { } operation &&
           operation.ContainingType.ToDisplayString()=="Crossing.Duel" && operation.ReturnType.SpecialType is SpecialType.System_Int32 or SpecialType.System_Void &&
           operation.Parameters.All(p=>p.RefKind==RefKind.None && IsSimple(p.Type)) &&
           operationBody.DescendantNodes().OfType<ObjectCreationExpressionSyntax>().Count(o=>o.Type.ToString()=="Scenario.Edit")==1)
        {
            string signature=text.ToString(Microsoft.CodeAnalysis.Text.TextSpan.FromBounds(method.SpanStart,operationBody.OpenBraceToken.SpanStart)).TrimEnd();
            semanticHelpers.Add(new {helper=method.Identifier.ValueText,signature,path=Path.GetRelativePath(root,tree.FilePath),
                sourceSha256=Hash(text.ToString()),methodAnchorSha256=Hash(text.ToString(method.Span)),
                returnType=operation.ReturnType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                parameters=operation.Parameters.Select(p=>new {name=p.Name,type=p.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)})});
        }
        if(method.Body is not {} body || method.ReturnType.ToString()!="void" || !method.Modifiers.Any(SyntaxKind.StaticKeyword))continue;
        var declaration=model.GetDeclaredSymbol(method);
        if(declaration!=null)
        {
            var calls=body.DescendantNodes().OfType<InvocationExpressionSyntax>().Select(call=>new {name=Method(model,call)?.Name,type=Method(model,call)?.ContainingType.ToDisplayString(),anchor=call.ToString(),line=Line(call),supported=SupportedCall(model,call)}).ToArray();
            methodInventory.Add(new {name=method.Identifier.ValueText,declaringType=declaration.ContainingType.ToDisplayString(),path=Path.GetRelativePath(root,tree.FilePath),line=Line(method),anchorSha256=Hash(method.ToString()),parameters=declaration.Parameters.Select(p=>new {name=p.Name,type=p.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)}),
                callers=callers.TryGetValue(declaration,out var foundCallers)?foundCallers:new List<object>(),
                openingCalls=calls.Where(c=>openings.Contains(c.name??"")).Select(c=>new {c.name,c.type,c.anchor,c.line}),
                fixtureCalls=calls.Where(c=>c.supported).Select(c=>new {c.name,c.type,c.anchor,c.line})});
        }
        var statements=body.Statements;
        // Observation-only markers split no assertions. Restrict to
        // top-level assertion exits immediately preceding an actual mutation,
        // exactly one known Duel symbol, no game reassignment/fork. A marker
        // records the current cursor/tick; it does not prove suffix isolation.
        if(declaration!=null && statements.Count>2)
        {
            var gameSymbols=new HashSet<ISymbol>(SymbolEqualityComparer.Default);
            foreach(var parameter in declaration.Parameters.Where(p=>p.Type.ToDisplayString()=="Crossing.Duel"))gameSymbols.Add(parameter);
            foreach(var local in body.DescendantNodes().OfType<VariableDeclaratorSyntax>())
                if(model.GetDeclaredSymbol(local) is ILocalSymbol symbol && symbol.Type.ToDisplayString()=="Crossing.Duel")gameSymbols.Add(symbol);
            if(gameSymbols.Count==1)
            {
                var g=gameSymbols.Single();
                bool reassigned=body.DescendantNodes().OfType<AssignmentExpressionSyntax>().Any(a=>SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(a.Left).Symbol,g));
                if(!reassigned)
                    for(int i=1;i<statements.Count-1;i++)
                    {
                        var st=statements[i]; var next=statements[i+1];
                        if(st is not ExpressionStatementSyntax {Expression:InvocationExpressionSyntax assertion} ||
                           Method(model,assertion)?.Name!="Require")continue;
                        if(next is not (ExpressionStatementSyntax or LocalDeclarationStatementSyntax))continue;
                        var mutates=next.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>().Any(call=>
                        {
                            var m=Method(model,call);
                            if(m==null)return false;
                            if(m.ContainingType.ToDisplayString()=="Crossing.Duel" && call.Expression is MemberAccessExpressionSyntax access &&
                               SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(access.Expression).Symbol,g))
                                return SupportedCall(model,call) || m.Name is "Apply" or "Step";
                            return m.Name is "Order" or "Advance" or "March" or "Until" &&
                                call.ArgumentList.Arguments.Any(a=>SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(a.Expression).Symbol,g));
                        });
                        if(!mutates)continue;
                        var flow=model.AnalyzeDataFlow(statements[0],st);
                        if(flow?.Succeeded!=true)continue;
                        if(g is ILocalSymbol localGame && !flow.VariablesDeclared.Contains(localGame,SymbolEqualityComparer.Default))continue;
                        var live=new List<object>();var omitted=new List<string>();var fields=new HashSet<string>(StringComparer.Ordinal);
                        void Flatten(string name,string expr,ITypeSymbol ty)
                        {
                            if(ty is INamedTypeSymbol tuple && tuple.IsTupleType)
                            {
                                foreach(var field in tuple.TupleElements)Flatten(name+Upper(field.Name),expr+"."+field.Name,field.Type);
                            }
                            else if(fields.Add(name))live.Add(new {name,type=ScalarType(ty),expression=expr});
                            else omitted.Add(expr+":colliding projection");
                        }
                        foreach(var symbol in flow.DataFlowsOut.Concat(declaration.Parameters).Distinct(SymbolEqualityComparer.Default))
                        {
                            if(symbol==null || SymbolEqualityComparer.Default.Equals(symbol,g))continue;
                            var ty=symbol is ILocalSymbol l?l.Type:symbol is IParameterSymbol p?p.Type:null;
                            if(ty==null)continue;
                            bool used=body.DescendantNodes().OfType<IdentifierNameSyntax>().Any(n=>n.SpanStart>st.Span.End && SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(n).Symbol,symbol));
                            if(!used)continue;
                            if(IsSimple(ty))Flatten(Upper(symbol.Name),symbol.Name,ty);
                            else omitted.Add(symbol.Name+":"+ty.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat));
                        }
                        int start=text.Lines.GetLineFromPosition(st.SpanStart).Start,end=st.FullSpan.End;
                        string anchor=text.ToString(Microsoft.CodeAnalysis.Text.TextSpan.FromBounds(start,end));
                        string token=Hash(declaration.ToDisplayString()+":"+st.ToString())[..12];
                        markers.Add(new {path=Path.GetRelativePath(root,tree.FilePath),method=declaration.Name,declaringType=declaration.ContainingType.ToDisplayString(),site="marker-"+declaration.Name.ToLowerInvariant()+"-"+token,
                            line=Line(st),game=g.Name,anchor,anchorSha256=Hash(anchor),sourceSha256=Hash(text.ToString()),outputs=live,omitted,
                            nextMutation=next.ToString(),qualification="observation-only; prior assertions remain live"});
                    }
            }
        }
        if(statements.Count<2)continue;
        var opened = new List<ISymbol>(); var fixtures=0;
        var methodSymbol=model.GetDeclaredSymbol(method);
        bool inherited=methodSymbol?.Parameters.Length>0 && methodSymbol.Parameters[0].Type.ToDisplayString()=="Crossing.Duel";
        if(inherited)opened.Add(methodSymbol!.Parameters[0]);
        for(int i=0;i<statements.Count-1;i++)
        {
            var st=statements[i];
            // Only an exact top-level contiguous prefix is a rewrite candidate.
            if(st is not (LocalDeclarationStatementSyntax or ExpressionStatementSyntax))break;
            var calls=st.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>().ToArray();
            bool failed=false;
            foreach(var c in calls)
            {
                var name=Method(model,c);
                if(name==null){failed=true;break;}
                if(SupportedMethod(name) && !SupportedCall(model,c)){failed=true;break;}
                if(name.Name is "Require" or "Assert" or "Until" or "Probe" or "CaptureCheckpoint" or "Fork" or "Staged" or "Step"){failed=true;break;}
                if(name.ContainingType.ToDisplayString()=="Crossing.Duel" && name.ReturnsVoid && !SupportedCall(model,c)){failed=true;break;}
                if(name.ContainingType.ToDisplayString()=="Crossing.Duel" && name.Name.StartsWith("Stage") && !SupportedCall(model,c)){failed=true;break;}
                if(!SupportedCall(model,c) && name.DeclaringSyntaxReferences.Any(r=>r.SyntaxTree.FilePath.StartsWith(tests) && r.GetSyntax().DescendantNodes().OfType<ObjectCreationExpressionSyntax>().Any(o=>o.Type.ToString()=="Scenario.Edit"))){failed=true;break;}
                if(!openings.Contains(name.Name) && name.Name is not ("Order" or "Preset") && !SupportedCall(model,c) &&
                    name.DeclaringSyntaxReferences.Any(r=>r.SyntaxTree.FilePath.StartsWith(tests) && r.GetSyntax().DescendantNodes().OfType<InvocationExpressionSyntax>().Any(x=>x.Expression.ToString() is "Require" or "Assert"))){failed=true;break;}
                if(openings.Contains(name.Name) && name.ReturnType.ToDisplayString()=="Crossing.Duel")
                {
                    // Reject explicit solo and custom positional calls for now.
                    if(c.ArgumentList.Arguments.Any(a=>a.NameColon?.Name.Identifier.ValueText=="solo" && a.Expression.ToString()!="false")){failed=true;break;}
                    var op=model.GetOperation(c) as Microsoft.CodeAnalysis.Operations.IInvocationOperation;
                    if(op==null || op.Arguments.Any(a=>a.Parameter?.Name=="solo" && (!a.Value.ConstantValue.HasValue || a.Value.ConstantValue.Value is not false))){failed=true;break;}
                    if(c.Parent is not EqualsValueClauseSyntax init || init.Parent is not VariableDeclaratorSyntax varDecl || model.GetDeclaredSymbol(varDecl) is not { } decl){failed=true;break;}
                    opened.Add(decl);
                }
                if(SupportedCall(model,c) && name.ContainingType.ToDisplayString()=="Crossing.Duel" && c.Expression is MemberAccessExpressionSyntax access)
                {
                    // All semantic fixture calls must operate on our single known world.
                    if(opened.Count!=1 || !SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(access.Expression).Symbol,opened[0])){failed=true;break;}
                    fixtures++;
                }
            }
            if(failed || opened.Count>1)break;
            if(opened.Count!=1 || fixtures==0 || !calls.Any(c=>SupportedCall(model,c)))continue;
            var flow=model.AnalyzeDataFlow(statements[0],st);
            if(flow?.Succeeded!=true)continue;
            var live=new List<object>(); var invalid=new List<string>();
            var outputs=new List<object>(); var bindings=new List<object>();
            var fields=new HashSet<string>(StringComparer.Ordinal);
            string Field(string name,string expression,ITypeSymbol ty)
            {
                if(!fields.Add(name))throw new InvalidOperationException("Duplicate scalar projection");
                outputs.Add(new {type=ScalarType(ty),name,expression});return "values."+name;
            }
            string Project(string name,string expression,ITypeSymbol ty)
            {
                if(ty is INamedTypeSymbol tuple && tuple.IsTupleType)
                    return "("+string.Join(",",tuple.TupleElements.Select(e=>e.Name+":"+Project(name+Upper(e.Name),expression+"."+e.Name,e.Type)))+")";
                return Field(name,expression,ty);
            }
            foreach(var symbol in flow.DataFlowsOut)
            {
                if(SymbolEqualityComparer.Default.Equals(symbol,opened[0]))continue;
                if(symbol is not ILocalSymbol local){invalid.Add(symbol.Name+":"+Type(symbol));continue;}
                var suffix=body.DescendantNodes().OfType<IdentifierNameSyntax>().Where(n=>n.SpanStart>st.Span.End && SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(n).Symbol,local)).ToArray();
                if(IsSimple(local.Type))
                {
                    live.Add(new {name=local.Name,type=Type(local),mode="scalar-or-typed-tuple",uses=suffix.Select(n=>n.ToString()).Distinct()});
                    bindings.Add(new {local=local.Name,expression=Project(Upper(local.Name),local.Name,local.Type)});
                    continue;
                }
                // A rules config used to open the actual game is an immutable
                // value authority; only use it after a directly verified Match(cfg).
                if(local.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)=="global::Crossing.RidgeConfig" &&
                   (local.DeclaringSyntaxReferences.Any(r=>r.GetSyntax() is VariableDeclaratorSyntax decl && decl.Initializer?.Value.ToString()==opened[0].Name+".Config") || statements.Take(i+1).SelectMany(x=>x.DescendantNodes()).OfType<InvocationExpressionSyntax>()
                    .Any(c=>openings.Contains(Method(model,c)?.Name??"") &&
                            c.ArgumentList.Arguments.Any(a=>a.Expression is IdentifierNameSyntax id && id.Identifier.ValueText==local.Name && SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(id).Symbol,local)))) &&
                   !statements.Take(i+1).SelectMany(x=>x.DescendantNodes()).OfType<InvocationExpressionSyntax>().Any(c=>Method(model,c)?.Name is "Adjust" or "ChangeActor"))
                {
                    live.Add(new {name=local.Name,type=Type(local),mode="same-opening-config",uses=suffix.Select(n=>n.ToString()).Distinct()});
                    bindings.Add(new {local=local.Name,expression=opened[0].Name+".Config"});continue;
                }
                // A captured immutable report/contact may be projected to
                // exact scalar properties only; never serialize an object graph.
                var uses=new SortedDictionary<string,ITypeSymbol>(StringComparer.Ordinal); bool pure=true;
                foreach(var n in suffix)
                {
                    SyntaxNode current=n;
                    while(current.Parent is MemberAccessExpressionSyntax access && access.Expression==current)current=access;
                    if(current==n || current is not ExpressionSyntax expression || model.GetTypeInfo(expression).Type is not { } ty || !IsSimple(ty)){pure=false;break;}
                    if(current.Parent is AssignmentExpressionSyntax assign && assign.Left==current){pure=false;break;}
                    if(current.ToString().Split('.').Length!=2){pure=false;break;}
                    uses[current.ToString()]=ty;
                }
                if(!pure){invalid.Add(symbol.Name+":"+Type(symbol));continue;}
                live.Add(new {name=local.Name,type=Type(local),mode="scalar-member-projection",uses=uses.Keys});
                var pairs=uses.Select(pair=>pair.Key.Split('.')[1]+"="+Project(Upper(local.Name)+Upper(pair.Key.Split('.')[1]),pair.Key,pair.Value));
                bindings.Add(new {local=local.Name,expression="new { "+string.Join(",",pairs)+" }"});
            }
            int sourceStart=text.Lines.GetLineFromPosition(method.SpanStart).Start;
            if(inherited)
            {
                foreach(var parameter in methodSymbol!.Parameters.Skip(1))
                {
                    var suffix=body.DescendantNodes().OfType<IdentifierNameSyntax>().Where(n=>n.SpanStart>st.Span.End && SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(n).Symbol,parameter)).ToArray();
                    if(suffix.Length==0)continue;
                    if(!IsSimple(parameter.Type)){invalid.Add(parameter.Name+":"+parameter.Type.ToDisplayString());continue;}
                    // Original parameter values must survive arbitrary caller
                    // geometry; restore from typed capture, not recomputation.
                    bindings.Add(new {local=parameter.Name,expression=Project(Upper(parameter.Name),parameter.Name,parameter.Type)});
                }
            }
            string prefix=text.ToString(Microsoft.CodeAnalysis.Text.TextSpan.FromBounds(sourceStart,st.FullSpan.End));
            string header=text.ToString(Microsoft.CodeAnalysis.Text.TextSpan.FromBounds(sourceStart,body.OpenBraceToken.FullSpan.End));
            all.Add(new {path=Path.GetRelativePath(root,tree.FilePath),method=method.Identifier.ValueText,parameters=method.ParameterList.Parameters.Select(p=>new{name=p.Identifier.ValueText,type=p.Type?.ToString()}),line=Line(method),cutLine=Line(st),game=opened[0].Name,inherited,callers=methodSymbol!=null && callers.TryGetValue(methodSymbol,out var sites)?sites:new List<object>(),fixtures,live,invalid,outputs,bindings,header,declaringType=model.GetDeclaredSymbol(method)?.ContainingType.ToDisplayString(),sourceSha256=Hash(text.ToString()),prefixSha256=Hash(prefix),prefix,qualification=invalid.Count==0?"typed-liveout-candidate":"unsupported-liveouts"});
        }
    }
}
Console.WriteLine(JsonSerializer.Serialize(new{schema=1,parsedSources=trees.Length,compilerErrors=0,candidates=all,helpers=semanticHelpers,methods=methodInventory,markers},new JsonSerializerOptions{WriteIndented=true}));
