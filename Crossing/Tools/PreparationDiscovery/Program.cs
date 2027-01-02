using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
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
static IMethodSymbol? Method(SemanticModel model, InvocationExpressionSyntax call) => CompilerFacts.Symbol(model,call).Symbol as IMethodSymbol;
static bool IsSimple(ITypeSymbol type) => type.SpecialType is SpecialType.System_Int32 or SpecialType.System_Boolean || type.TypeKind == TypeKind.Enum ||
    type is INamedTypeSymbol named && named.IsTupleType && named.TupleElements.All(e => IsSimple(e.Type));
if(args.Length is <1 or >2) throw new ArgumentException("usage: Discovery <Crossing repository root>");
var root=Path.GetFullPath(args[0]); var tests=Path.Combine(root,"Crossing","Tests");
// Reject ambiguous operation identities before parsing a world or emitting facts.
var operationSource=File.ReadAllText(Path.Combine(root,"Crossing","Tools","preparation_operations.json"));
JsonDocument document;
try
{
    document=JsonDocument.Parse(operationSource,
        new JsonDocumentOptions { AllowDuplicateProperties=false });
}
catch(JsonException error)
{
    Console.Error.WriteLine($"Invalid preparation catalogue: {error.Message}");
    Environment.ExitCode=1;
    return;
}
using var catalogue=document;
var contract=catalogue.RootElement;
if(contract.ValueKind!=JsonValueKind.Object || contract.EnumerateObject().Count()!=2 ||
   !contract.TryGetProperty("schema",out var schema) || schema.ValueKind!=JsonValueKind.Number ||
   !schema.TryGetInt32(out var version) || version!=1 ||
   !contract.TryGetProperty("operations",out var entries) || entries.ValueKind!=JsonValueKind.Array)
{
    Console.Error.WriteLine("Unknown preparation catalogue schema.");
    Environment.ExitCode=1;
    return;
}
var sourcePatterns=new List<string>{Path.Combine(tests,"*.cs")};
var properties=Path.Combine(tests,"CheckSources.props");
var propertySource=File.ReadAllText(properties);
var sources = new SortedSet<string>(Directory.EnumerateFiles(tests,"*.cs"), StringComparer.Ordinal);
foreach(var attr in XDocument.Parse(propertySource).Descendants("Compile").Attributes("Include"))
{
    var p=Path.GetFullPath(Path.Combine(tests,attr.Value));
    sourcePatterns.Add(p);
    if(Path.GetFileName(p).Contains('*')) foreach(var f in Directory.EnumerateFiles(Path.GetDirectoryName(p)!,Path.GetFileName(p))) sources.Add(f);
    else sources.Add(p);
}
var parse=new CSharpParseOptions(LanguageVersion.CSharp9,preprocessorSymbols:new[]{"CROSSING_CHECKS","NET","NET11_0","NETCOREAPP"});
if(args.Length==2)
{
    var overlayTests=Path.Combine(args[1],"Crossing","Tests");
    if(Directory.Exists(overlayTests))
        foreach(var f in Directory.EnumerateFiles(overlayTests,"*.cs"))
            sources.Add(Path.Combine(tests,Path.GetFileName(f)));
}
var trees=sources.Select(f=> {
    string overlay=args.Length==2?Path.Combine(args[1],Path.GetRelativePath(root,f)):"";
    return CSharpSyntaxTree.ParseText(File.ReadAllText(File.Exists(overlay)?overlay:f),parse,path:f);
}).ToArray();
var sourceAuthority=new
{
    patterns=sourcePatterns.Select(p=>Path.GetRelativePath(root,p)).ToArray(),
    sources=trees.ToDictionary(t=>Path.GetRelativePath(root,t.FilePath),t=>Hash(t.GetText().ToString())),
    configuration=new Dictionary<string,string>
    {
        [Path.GetRelativePath(root,properties)]=Hash(propertySource),
        ["Crossing/Tools/preparation_operations.json"]=Hash(operationSource)
    }
};
var refs=((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Where(p=>!p.Contains("Microsoft.CodeAnalysis")).Select(p=>MetadataReference.CreateFromFile(p));
var compilation=CSharpCompilation.Create("Crossing.Discovery",trees,refs,new CSharpCompilationOptions(OutputKind.ConsoleApplication,nullableContextOptions:NullableContextOptions.Enable));
var errors=compilation.GetDiagnostics().Where(d=>d.Severity==DiagnosticSeverity.Error).ToArray();
if(errors.Length!=0){foreach(var e in errors.Take(12)) Console.Error.WriteLine(e); throw new InvalidOperationException($"Compilation has {errors.Length} errors; no semantic claims.");}
// The runtime generated switches and compiler admission use one typed
// operation catalogue. A name without its exact resolved signature is
// never accepted, and a nullable delegate is admitted only as literal null.
var operations=entries.EnumerateArray().ToDictionary(r=>r.GetProperty("helper").GetString()!,StringComparer.Ordinal);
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
    if(CompilerFacts.Operation(model,call) is not Microsoft.CodeAnalysis.Operations.IInvocationOperation invocation)return false;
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
string[] readyOpenings={"DeployedMatch","Match","CrossingMatch","DeployedFieldDeck","ProjectRoad","OpenCrossingSettlement"};
string[] openings=readyOpenings.Concat(new[]{"ScaleBattle","Open","CapacityGame","AdminEconomy"}).ToArray();
bool ReturnsGame(ITypeSymbol type) => type.ToDisplayString()=="Crossing.Duel" ||
    type is INamedTypeSymbol tuple && tuple.IsTupleType && tuple.TupleElements.Count(e=>e.Type.ToDisplayString()=="Crossing.Duel")==1;
// Both two-human and paired Solo openings can supply a deterministic prefix.
bool FixedSoloMode(SemanticModel model,InvocationExpressionSyntax call) =>
    CompilerFacts.Operation(model,call) is IInvocationOperation op &&
    !op.Arguments.Any(arg=>arg.Parameter?.Name=="solo" &&
        arg.Value.ConstantValue is not { HasValue:true,Value:bool });
bool Same(ISymbol? left,ISymbol? right) => left!=null && SymbolEqualityComparer.Default.Equals(left,right);
var scenarioType=compilation.GetTypeByMetadataName("Crossing.Scenario");
bool GameplayBoundary(IMethodSymbol? method) => method is { IsStatic:true } &&
    Same(method.ContainingType,scenarioType) && method.Name is "StartTimedGameplay" or "TimedGameplay";
// Only these two production getters were reviewed as stable. This binds their
// identity and shape, not their bodies: review them again if either changes.
IPropertySymbol? ReviewedGetter(INamedTypeSymbol? owner,string name) =>
    owner?.GetMembers(name).OfType<IPropertySymbol>().SingleOrDefault(p=>p.IsStatic && p.GetMethod!=null &&
        p.SetMethod==null && p.Parameters.Length==0 && p.RefKind==RefKind.None && Same(p.Type,owner));
var mapType=compilation.GetTypeByMetadataName("Crossing.RidgeMap");
var referenceMap=ReviewedGetter(mapType,"Reference");
var standardConfig=ReviewedGetter(compilation.GetTypeByMetadataName("Crossing.RidgeConfig"),"Standard");
var proposals=compilation.GetTypeByMetadataName("Crossing.Scenario+Situation")?.GetMembers("Proposals").OfType<IMethodSymbol>()
    .SingleOrDefault(m=>m.IsStatic && !m.IsGenericMethod && m.Parameters.Length==1 &&
        m.Parameters[0].RefKind==RefKind.None && Same(m.Parameters[0].Type,mapType) && Same(m.ReturnType,mapType));
// A forwarded opening takes only constants, the two reviewed production getters
// and the exact map proposal helper. Anything else, or a conversion that
// would run user code, is refused.
bool PureArgument(SemanticModel model,ExpressionSyntax value)
{
    if(model.GetConversion(value).IsUserDefined)return false;
    if(model.GetConstantValue(value).HasValue)return true;
    if(value is InvocationExpressionSyntax call)
        return Same(proposals,Method(model,call)) && call.ArgumentList.Arguments.Count==1 &&
            PureArgument(model,call.ArgumentList.Arguments[0].Expression);
    if(value is not (MemberAccessExpressionSyntax or IdentifierNameSyntax))return false;
    var symbol=CompilerFacts.Symbol(model,value).Symbol;
    return Same(referenceMap,symbol) || Same(standardConfig,symbol);
}
// A parameterless one-expression method that only returns an ordinary ready
// opening is that opening. Anything else stays its own, unrecognized method.
IMethodSymbol? Opener(SemanticModel model,InvocationExpressionSyntax call)
{
    var method=Method(model,call);
    if(method is not { IsStatic:true,IsGenericMethod:false } || method.Parameters.Length!=0 ||
       method.ContainingType.ToDisplayString()!="Crossing.DuelChecks" || method.ReturnType.ToDisplayString()!="Crossing.Duel" ||
       method.DeclaringSyntaxReferences.Length!=1 ||
       method.DeclaringSyntaxReferences[0].GetSyntax() is not MethodDeclarationSyntax { ExpressionBody:{ Expression:InvocationExpressionSyntax inner } })
        return method;
    var owner=CompilerFacts.Model(compilation,inner.SyntaxTree);
    var target=Method(owner,inner);
    if(target==null || target.ContainingType.ToDisplayString()!="Crossing.DuelChecks" ||
       target.ReturnType.ToDisplayString()!="Crossing.Duel" || !readyOpenings.Contains(target.Name) || !FixedSoloMode(owner,inner) ||
       !inner.ArgumentList.Arguments.All(a=>PureArgument(owner,a.Expression)))
        return method;
    return target;
}
var all = new List<object>();
var loopDomains = new List<object>();
var phaseMarkers = new List<object>();
var earlyFrontiers = new List<object>();
var markers = new List<object>();
var semanticHelpers = new List<object>();
var methodInventory = new List<object>();
// Only defer reads of already evaluated values and built-in comparisons.
bool DeferredValue(IOperation? value) => value switch
{
    { ConstantValue.HasValue:true } => true,
    ILocalReferenceOperation or IParameterReferenceOperation => true,
    IConversionOperation { OperatorMethod:null,IsChecked:false,IsImplicit:true } converted => DeferredValue(converted.Operand),
    IBinaryOperation { OperatorMethod:null,OperatorKind:BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals } comparison =>
        DeferredValue(comparison.LeftOperand) && DeferredValue(comparison.RightOperand),
    IConditionalOperation choice => DeferredValue(choice.Condition) &&
        DeferredValue(choice.WhenTrue) && DeferredValue(choice.WhenFalse),
    _ => false
};
bool HasSkippingStatement(IEnumerable<StatementSyntax> statements) =>
    statements.Any(st=>st.DescendantNodesAndSelf(n=>n is not (LocalFunctionStatementSyntax or AnonymousFunctionExpressionSyntax))
        .Any(n=>n is ReturnStatementSyntax or GotoStatementSyntax or BreakStatementSyntax or ContinueStatementSyntax or LabeledStatementSyntax));
// A caller-owned world is passed to a leaf at an unconditional statement
// in a literal foreach nest. Other control and binding styles remain live.
bool InheritedDispatch(SemanticModel model,InvocationExpressionSyntax call,MethodDeclarationSyntax owner,IMethodSymbol target,
    out string? eagerOpening)
{
    eagerOpening=null;
    if(target is not { IsStatic:true,ReturnsVoid:true } || target.Parameters.Length<2 ||
       target.Parameters[0].Type.ToDisplayString()!="Crossing.Duel" ||
       target.Parameters.Any(p=>p.RefKind!=RefKind.None) ||
       CompilerFacts.Operation(model,call) is not IInvocationOperation invoke ||
       invoke.Arguments.Length!=target.Parameters.Length ||
       invoke.Arguments.Where((a,i)=>a.ArgumentKind!=ArgumentKind.Explicit || a.Parameter?.Ordinal!=i ||
           a.Syntax is not ArgumentSyntax { NameColon:null }).Any() ||
       Unconverted(invoke.Arguments[0].Value) is not IInvocationOperation { TargetMethod.MethodKind:MethodKind.LocalFunction } start ||
       start.Arguments.Any(a=>a.ArgumentKind!=ArgumentKind.Explicit || a.Parameter?.RefKind!=RefKind.None) ||
       call.Parent is not ExpressionStatementSyntax statement || owner.Body==null)
        return false;
    if(start.Arguments.Any(a=>!DeferredValue(a.Value)))
    {
        // Retain the exact eager survey expression when deferring only the
        // proven local factory. No conversion or extra argument may move.
        if(start.Arguments.Length!=1 || start.Syntax is not InvocationExpressionSyntax { Expression:IdentifierNameSyntax } ||
           start.Arguments[0] is not { InConversion.IsIdentity:true, Syntax:ArgumentSyntax { NameColon:null, Expression:InvocationExpressionSyntax expression } } argument ||
           argument.Parameter?.Type.ToDisplayString()!="Crossing.RidgeMap" ||
           statement.ToString()!=call+";" ||
           owner.DescendantTokens().Any(t=>t.ValueText is "__preparedOpening" or "_"))
            return false;
        eagerOpening=expression.ToString();
    }
    SyntaxNode current=statement;
    while(current.Parent is BlockSyntax block)
    {
        if(HasSkippingStatement(block.Statements.TakeWhile(st=>st!=current)))
            return false;
        if(block==owner.Body)return true;
        if(block.Parent is not ForEachStatementSyntax loop ||
           CompilerFacts.Operation(model,loop.Expression) is not IArrayCreationOperation { Initializer:{} values } ||
           values.ElementValues.Length==0 ||
           values.ElementValues.Any(value=>value.ConstantValue is not { HasValue:true,Value:int or bool }))
            return false;
        if(model.GetDeclaredSymbol(loop) is not ILocalSymbol variable ||
           CompilerFacts.Flow(model,block.Statements.First(),block.Statements.Last())?.WrittenInside.Any(s=>Same(s,variable))!=false)
            return false;
        current=loop;
    }
    return false;
}
var callers = new Dictionary<IMethodSymbol,List<object>>(SymbolEqualityComparer.Default);
foreach(var t in trees.Where(t=>Path.GetDirectoryName(t.FilePath)==tests))
{
    var m=CompilerFacts.Model(compilation,t);
    foreach(var call in CompilerFacts.Tree(t).Invocations)
    {
        var target=Method(m,call);
        if(target==null || target.ContainingType.ToDisplayString()!="Crossing.DuelChecks") continue;
        var owner=call.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault();
        if(owner==null)continue;
        var loops=call.Ancestors().OfType<ForEachStatementSyntax>().Select(l=>new {variable=l.Identifier.ValueText,domain=l.Expression.ToString()}).ToArray();
        var forLoops=call.Ancestors().OfType<ForStatementSyntax>().Select(l=>l.ToString().Split('{')[0]).ToArray();
        var callArgs=call.ArgumentList.Arguments.Select(a=> {
            var constant=m.GetConstantValue(a.Expression);
            var argument=CompilerFacts.Symbol(m,a.Expression).Symbol;
            string? enumMember=argument is IFieldSymbol { HasConstantValue:true,ContainingType.TypeKind:TypeKind.Enum } field &&
                field.ContainingType.GetMembers().OfType<IFieldSymbol>().Count(value=>value.HasConstantValue &&
                    Equals(value.ConstantValue,field.ConstantValue))==1 ? field.Name:null;
            return new {expression=a.Expression.ToString(),type=CompilerFacts.Type(m,a.Expression).Type?.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                symbol=argument?.ToDisplayString(),enumMember,constant=constant.HasValue,
                constantValue=constant.HasValue?constant.Value:null};});
        var context=owner.ToString();
        bool inherited=InheritedDispatch(m,call,owner,target,out var eagerOpening);
        var item=new {path=Path.GetRelativePath(root,t.FilePath),owner=owner.Identifier.ValueText,line=Line(call),anchor=call.ToString(),anchorSha256=Hash(call.ToString()),ownerSha256=Hash(context),arguments=callArgs,loops,forLoops,
            inheritedDispatch=inherited,eagerOpening=inherited?eagerOpening:null,
            openingProducer=call.ArgumentList.Arguments.FirstOrDefault()?.Expression is InvocationExpressionSyntax opening &&
                Method(m,opening) is { } producer ? SymbolId(producer):null};
        if(!callers.TryGetValue(target,out var items))callers[target]=items=new List<object>();
        items.Add(item);
    }
}
// Full test symbol graph, including yielded or array-stored method groups.
// Dynamic delegate invokes are recorded as barriers, not falsely resolved.
var graphNodes=new Dictionary<string,object>();
var graphEdges=new List<object>();
string SymbolId(IMethodSymbol method)
{
    var loc=method.DeclaringSyntaxReferences.FirstOrDefault();
    return method.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat)+"@"+
        (loc==null?"metadata":Path.GetRelativePath(root,loc.SyntaxTree.FilePath)+":"+loc.Span.Start);
}
foreach(var sourceTree in trees.Where(t=>Path.GetDirectoryName(t.FilePath)==tests))
{
    var sem=CompilerFacts.Model(compilation,sourceTree); var syntax=sourceTree.GetRoot();
    foreach(var node in CompilerFacts.Tree(sourceTree).Callables)
    {
        var symbol=node is MethodDeclarationSyntax methodNode?sem.GetDeclaredSymbol(methodNode):
            sem.GetDeclaredSymbol((LocalFunctionStatementSyntax)node);
        if(symbol is not IMethodSymbol owner)continue;
        string ownerId=SymbolId(owner);
        graphNodes[ownerId]=new{id=ownerId,name=owner.Name,declaringType=owner.ContainingType.ToDisplayString(),
            path=Path.GetRelativePath(root,sourceTree.FilePath),line=Line(node),anchorSha256=Hash(node.ToString())};
        if(node is LocalFunctionStatementSyntax && node.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault() is {} outer &&
            sem.GetDeclaredSymbol(outer) is IMethodSymbol outerSymbol)
            graphEdges.Add(new{from=SymbolId(outerSymbol),to=ownerId,kind="lexically-declared-local-function",anchor=owner.Name,line=Line(node),targetType=owner.ContainingType.ToDisplayString(),dynamicDispatch=false});
        foreach(var child in CompilerFacts.Tree(sourceTree).Owned[node])
        {
            IMethodSymbol? target=null; string kind;
            if(child is InvocationExpressionSyntax invocation){target=Method(sem,invocation);kind="invocation";}
            else
            {
                if(child.Parent is InvocationExpressionSyntax call && call.Expression==child || child.Parent is MemberAccessExpressionSyntax access && access.Name==child)continue;
                target=CompilerFacts.Symbol(sem,child).Symbol as IMethodSymbol;kind="method-group-reference";
            }
            if(target==null)continue;
            bool dynamic=target.MethodKind==MethodKind.DelegateInvoke || target.IsVirtual || target.IsAbstract || target.ContainingType.TypeKind==TypeKind.Interface;
            bool testTarget=target.DeclaringSyntaxReferences.Any(r=>Path.GetDirectoryName(r.SyntaxTree.FilePath)==tests);
            bool opening=ReturnsGame(target.ReturnType) && openings.Contains(target.Name) &&
                target.ContainingType.ToDisplayString() is "Crossing.Scenario" or "Crossing.DuelChecks";
            if(!testTarget && !dynamic && !opening)continue;
            graphEdges.Add(new{from=ownerId,to=SymbolId(target),kind=opening?"fresh-world-factory":kind,anchor=child.ToString(),line=Line(child),
                targetType=target.ContainingType.ToDisplayString(),dynamicDispatch=dynamic});
        }
    }
}
// Typed family registrations. The suite table is a static field, so the method
// graph above cannot show them. A row is emitted only for a static method group
// in a straight-line family list, wrapped by FromProbe for the entry's own owner.
// Checks.Resolve, Suite, RunFamilies and FromProbe were reviewed: they run the
// selected Family's Test and keep its Name. This binds their identities, not
// their bodies: review them again if any changes.
INamedTypeSymbol checksType=compilation.GetTypeByMetadataName("Checks") ?? throw new InvalidDataException("Missing suite owner.");
var entryType=compilation.GetTypeByMetadataName("Checks+Entry");
var familyType=compilation.GetTypeByMetadataName("Checks+Family");
var identifiers=trees.SelectMany(t=>CompilerFacts.Tree(t).Identifiers).ToLookup(n=>n.Identifier.ValueText,StringComparer.Ordinal);
IOperation? Typed(SyntaxNode? node) => node==null?null:CompilerFacts.Operation(CompilerFacts.Model(compilation,node.SyntaxTree),node);
IOperation? Unconverted(IOperation? value)
{
    while(value is IConversionOperation { OperatorMethod:null } conversion)value=conversion.Operand;
    return value;
}
IOperation? Argument(IEnumerable<IArgumentOperation> given,string name) => given.SingleOrDefault(a=>a.Parameter?.Name==name)?.Value;
string? Literal(IOperation? value) => Unconverted(value) is { } constant && constant.ConstantValue.HasValue ? constant.ConstantValue.Value as string : null;
IMethodSymbol? Delegated(IOperation? value) =>
    Unconverted(value) is IDelegateCreationOperation { Target:IMethodReferenceOperation { Instance:null } target } &&
    target.Method.IsStatic && target.Method.Parameters.Length==0 ? target.Method : null;
// Every mention in the compilation, including field initializers and unresolved ones.
IEnumerable<IdentifierNameSyntax> References(ISymbol symbol) => identifiers[symbol.Name].Where(n=>
{
    var found=CompilerFacts.Symbol(CompilerFacts.Model(compilation,n.SyntaxTree),n);
    return Same(found.Symbol,symbol) || found.CandidateSymbols.Any(c=>Same(c,symbol));
});
ExpressionSyntax Whole(IdentifierNameSyntax name)
{
    ExpressionSyntax value=name;
    while(value.Parent is MemberAccessExpressionSyntax access && access.Name==value)value=access;
    return value;
}
IOperation? Consumer(IOperation? value)
{
    var parent=value?.Parent;
    while(parent is IDelegateCreationOperation or IConversionOperation { OperatorMethod:null })parent=parent.Parent;
    return parent;
}
bool Equality(IOperation? use) => use is IBinaryOperation { OperatorKind:BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals } comparison &&
    (comparison.OperatorMethod==null || comparison.OperatorMethod.ContainingType.SpecialType is SpecialType.System_Delegate or SpecialType.System_MulticastDelegate);
// A local list or its loop variable whose delegates are only compared or named.
bool ComparedOnly(ILocalSymbol local)
{
    var uses=References(local).Select(n=>Typed(n)).ToArray();
    return uses.Length!=0 && uses.All(use=>use is ILocalReferenceOperation && Consumer(use) is { } consumer && (Equality(consumer) ||
        consumer is IPropertyReferenceOperation { Property:{ Name:"Method",ContainingType.SpecialType:SpecialType.System_Delegate },
            Parent:IPropertyReferenceOperation { Property:{ Name:"Name",Type.SpecialType:SpecialType.System_String } } } ||
        consumer is IForEachLoopOperation { LoopControlVariable:IVariableDeclaratorOperation each } && ComparedOnly(each.Symbol)));
}
string DelegateUse(IdentifierNameSyntax name)
{
    var whole=Whole(name);
    if(whole.Parent is InvocationExpressionSyntax call && call.Expression==whole)return "invocation";
    var typed=Typed(whole);
    if((typed is IDelegateCreationOperation made?made.Target:typed) is not IMethodReferenceOperation reference)return "unresolved";
    var consumer=Consumer(reference);
    if(Equality(consumer))return "comparison";
    if(consumer is IArgumentOperation { Parameter.Name:"Test",Parent:IObjectCreationOperation creation } && Same(creation.Type,familyType))return "family";
    if(consumer is IArrayInitializerOperation { Parent:IArrayCreationOperation { Parent:IVariableInitializerOperation {
           Parent:IVariableDeclaratorOperation list } } } && ComparedOnly(list.Symbol))return "comparison";
    return consumer is IReturnOperation { Kind:OperationKind.YieldReturn }?"yield":"escape";
}
object[] Mentions(IMethodSymbol method) => References(method).Select(n=>(object)new{
    path=Path.GetRelativePath(root,n.SyntaxTree.FilePath),line=Line(n),
    use=Whole(n).Parent is ArgumentSyntax { Parent.Parent:InvocationExpressionSyntax call } &&
        Typed(call) is INameOfOperation ? "name-only":DelegateUse(n)}).ToArray();
IOperation? SoleCall(IMethodSymbol method)
{
    if(method.DeclaringSyntaxReferences.Length!=1 || method.DeclaringSyntaxReferences[0].GetSyntax() is not MethodDeclarationSyntax declared)return null;
    if(declared.ExpressionBody!=null)return Typed(declared.ExpressionBody.Expression);
    return declared.Body is { Statements.Count:1 } body && body.Statements[0] is ExpressionStatementSyntax only?Typed(only.Expression):null;
}
IMethodSymbol runner=checksType.GetMembers("RunFamilies").OfType<IMethodSymbol>().Single();
IEnumerable<(string Suite,IObjectCreationOperation Entry)> SuiteEntries()
{
    var table=checksType.GetMembers("Suites").OfType<IFieldSymbol>().Single(f=>f.IsStatic && f.IsReadOnly).DeclaringSyntaxReferences.Single().GetSyntax();
    if(table is not VariableDeclaratorSyntax { Initializer.Value:InitializerExpressionSyntax suites })yield break;
    foreach(var expression in suites.Expressions)
        if(Unconverted(Typed(expression)) is IObjectCreationOperation entry && Same(entry.Type,entryType) &&
           Literal(Argument(entry.Arguments,"Key")) is { } suite)yield return (suite,entry);
}
// A nonconstant or escaping dispatch could also select this suite.
int Dispatches(string suite) => References(runner).Count(n=>Whole(n).Parent is not InvocationExpressionSyntax call || Typed(call) is not IInvocationOperation run ||
    Literal(Argument(run.Arguments,"suite")) is not { } other || other==suite);
// The one expression a parameterless lambda runs. A void lambda can also hold
// the compiler's own empty return.
IOperation? SoleResult(IOperation? value)
{
    if(Unconverted(value) is not IDelegateCreationOperation { Target:IAnonymousFunctionOperation lambda } || lambda.Symbol.Parameters.Length!=0)return null;
    var body=lambda.Body.Operations.Where(o=>o is not IReturnOperation { ReturnedValue:null,IsImplicit:true }).ToArray();
    return body.Length!=1?null:Unconverted(body[0] is IReturnOperation returned?returned.ReturnedValue:(body[0] as IExpressionStatementOperation)?.Operation);
}
// Direct tests: a suite that only runs its own families and takes them from
// ProbeFamilies over one static array of method groups. ProbeFamilies names an
// undivided probe Type.Method and runs that delegate unchanged, and it compares
// or looks up every probe it divides. ValidateFamilies only checks membership.
// Both were reviewed like the methods above: review them again if either changes.
IEnumerable<object> ProbeRegistrations()
{
    var expander=checksType.GetMembers("ProbeFamilies").OfType<IMethodSymbol>().Single();
    var validator=checksType.GetMembers("ValidateFamilies").OfType<IMethodSymbol>().Single();
    var enumerable=compilation.GetTypeByMetadataName("System.Linq.Enumerable");
    foreach(var (suite,entry) in SuiteEntries())
    {
        if(SoleResult(Argument(entry.Arguments,"Test")) is not IInvocationOperation dispatch || !Same(dispatch.TargetMethod,runner) ||
           Literal(Argument(dispatch.Arguments,"suite"))!=suite)continue;
        // Appended families never change the probes before them.
        var families=SoleResult(Argument(entry.Arguments,"Families"));
        while(families is IInvocationOperation { TargetMethod.Name:"Concat" } joined && Same(joined.TargetMethod.ContainingType,enumerable))
            families=Unconverted(Argument(joined.Arguments,"first"));
        if(families is not IInvocationOperation expanded || !Same(expanded.TargetMethod,expander) ||
           Unconverted(Argument(expanded.Arguments,"probes")) is not IInvocationOperation { Instance:null,Arguments.Length:0 } listing ||
           Unconverted(SoleCall(listing.TargetMethod)) is not IArrayCreationOperation { Initializer:{ } probes })continue;
        var list=listing.TargetMethod;
        // Any computed, captured or instance delegate leaves the whole list out.
        if(probes.ElementValues.Any(value=>Delegated(value)==null))continue;
        string ListUse(IdentifierNameSyntax name)
        {
            if(Whole(name).Parent is not InvocationExpressionSyntax call || call.Expression!=Whole(name))return "escape";
            if(call.SyntaxTree==listing.Syntax.SyntaxTree && call.Span==listing.Syntax.Span)return "registration";
            return Consumer(Typed(call)) is ISwitchExpressionArmOperation { Guard:null,Pattern:IConstantPatternOperation pattern,
                       Parent:ISwitchExpressionOperation { Value:IParameterReferenceOperation { Parameter:{ Name:"suite" } parameter } } } &&
                   Same(parameter.ContainingSymbol,validator) && Literal(pattern.Value)==suite?"validation":"escape";
        }
        var listUses=References(list).Select(ListUse).ToArray();
        int dispatches=Dispatches(suite);
        var sources=References(list).Select(node=>node.SyntaxTree).Append(entry.Syntax.SyntaxTree)
            .Append(probes.Syntax.SyntaxTree).Distinct().ToDictionary(t=>Path.GetRelativePath(root,t.FilePath),t=>Hash(t.GetText().ToString()));
        foreach(var value in probes.ElementValues)
        {
            var test=Delegated(value)!;
            yield return new{suite,list=SymbolId(list),name=test.ContainingType.Name+"."+test.Name,method=SymbolId(test),line=Line(value.Syntax),
                dispatches,listUses,sources,references=Mentions(test)};
        }
    }
}
IEnumerable<object> FamilyRegistrations()
{
    var wrapper=checksType.GetMembers("FromProbe").OfType<IMethodSymbol>().Single();
    foreach(var (suite,entry) in SuiteEntries())
    {
        if(Delegated(Argument(entry.Arguments,"Test")) is not { } owner ||
           Unconverted(Argument(entry.Arguments,"Families")) is not IDelegateCreationOperation { Target:IAnonymousFunctionOperation lambda } ||
           lambda.Body.Operations.Length!=1 || lambda.Body.Operations[0] is not IReturnOperation returned ||
           Unconverted(returned.ReturnedValue) is not IInvocationOperation wrapped || !Same(wrapped.TargetMethod,wrapper) ||
           !Same(Delegated(Argument(wrapped.Arguments,"original")),owner) ||
           Unconverted(Argument(wrapped.Arguments,"cases")) is not IInvocationOperation { Instance:null,Arguments.Length:0 } listing ||
           SoleCall(owner) is not IInvocationOperation dispatch || !Same(dispatch.TargetMethod,runner) ||
           Literal(Argument(dispatch.Arguments,"suite"))!=suite)continue;
        var list=listing.TargetMethod;
        if(list.DeclaringSyntaxReferences.Length!=1 ||
           list.DeclaringSyntaxReferences[0].GetSyntax() is not MethodDeclarationSyntax { Body:{ } block })continue;
        // Any branch, loop, other statement or computed name leaves the whole list out.
        var cases=block.Statements.Select(s=>s is YieldStatementSyntax { Expression:{ } item }?Unconverted(Typed(item)) as IObjectCreationOperation:null).ToArray();
        if(cases.Any(c=>c==null || !Same(c.Type,familyType) || c.Initializer!=null || Literal(Argument(c.Arguments,"Name"))==null))continue;
        foreach(var family in cases.OfType<IObjectCreationOperation>())
        {
            if(Delegated(Argument(family.Arguments,"Test")) is not { } test ||
               family.Arguments.Any(a=>a.ArgumentKind!=ArgumentKind.DefaultValue && a.Parameter?.Name is not ("Name" or "Test")))continue;
            yield return new{suite,owner=SymbolId(owner),list=SymbolId(list),name=Literal(Argument(family.Arguments,"Name")),method=SymbolId(test),line=Line(family.Syntax),
                dispatches=Dispatches(suite),ownerReferences=References(owner).Count(),listReferences=References(list).Count(),
                references=Mentions(test)};
        }
    }
}
bool StraightPrefix(BlockSyntax body,StatementSyntax target) => body.Statements.TakeWhile(s=>s!=target)
    .All(s=>s is LocalDeclarationStatementSyntax or LocalFunctionStatementSyntax or ExpressionStatementSyntax);

// Resolve a statically assembled suite's named child list through the same
// FromProbe and Family.Probe symbols used by the dispatcher.
IEnumerable<object> NestedProbeBindings()
{
    var wrapper=checksType.GetMembers("FromProbe").OfType<IMethodSymbol>().Single();
    var enumerable=compilation.GetTypeByMetadataName("System.Linq.Enumerable");
    IInvocationOperation[]? Wrappers(IOperation? operation,HashSet<IFieldSymbol> initializers,HashSet<SyntaxTree> inputs)
    {
        if(Unconverted(operation) is IFieldReferenceOperation { Field:{ IsStatic:true,IsReadOnly:true } field } &&
            field.DeclaringSyntaxReferences.SingleOrDefault()?.GetSyntax() is VariableDeclaratorSyntax { Initializer.Value:{ } value } &&
            !References(field).Any(use=>Whole(use).Parent is AssignmentExpressionSyntax assign && assign.Left==Whole(use)))
        {
            if(!initializers.Add(field))return null;
            inputs.Add(value.SyntaxTree);
            try { return Wrappers(Typed(value),initializers,inputs); }
            finally { initializers.Remove(field); }
        }
        if(Unconverted(operation) is not IInvocationOperation call)return null;
        if(Same(call.TargetMethod,wrapper))return new[]{call};
        if(!Same(call.TargetMethod.ContainingType,enumerable))return null;
        if(call.TargetMethod.Name=="ToArray" && call.Arguments.Length==1)return Wrappers(call.Arguments[0].Value,initializers,inputs);
        if(call.TargetMethod.Name!="Concat" || call.Arguments.Length!=2)return null;
        var first=Wrappers(call.Arguments[0].Value,initializers,inputs);
        var second=Wrappers(call.Arguments[1].Value,initializers,inputs);
        return first!=null && second!=null?first.Concat(second).ToArray():null;
    }
    foreach(var (suite,entry) in SuiteEntries())
    {
        var inputs=new HashSet<SyntaxTree>{entry.Syntax.SyntaxTree};
        if(SoleResult(Argument(entry.Arguments,"Test")) is not IInvocationOperation route || !Same(route.TargetMethod,runner) ||
            Literal(Argument(route.Arguments,"suite"))!=suite || Dispatches(suite)!=1 ||
            Wrappers(SoleResult(Argument(entry.Arguments,"Families")),new(SymbolEqualityComparer.Default),inputs) is not {} wrappers)continue;
        foreach(var wrap in wrappers)
        {
            if(Delegated(Argument(wrap.Arguments,"original")) is not {} owner ||
                Unconverted(Argument(wrap.Arguments,"cases")) is not IInvocationOperation { Instance:null,Arguments.Length:0 } listing ||
                listing.TargetMethod.DeclaringSyntaxReferences.SingleOrDefault()?.GetSyntax() is not MethodDeclarationSyntax { Body:{ } body })continue;
            var model=CompilerFacts.Model(compilation,body.SyntaxTree);
            foreach(var loop in body.Statements.OfType<ForEachStatementSyntax>())
            {
                var statement=loop.Statement is BlockSyntax { Statements.Count:1 } group?group.Statements[0]:loop.Statement;
                if(!StraightPrefix(body,loop) || statement is not YieldStatementSyntax { Expression:WithExpressionSyntax with } ||
                    model.GetDeclaredSymbol(loop) is not {} variable ||
                    Unconverted(Typed(loop.Expression)) is not IArrayCreationOperation { Initializer:{ } init } ||
                    Typed(with.Expression) is not IInvocationOperation probe || !Same(probe.TargetMethod.ContainingType,familyType) ||
                    probe.TargetMethod.Name!="Probe" || Unconverted(Argument(probe.Arguments,"test")) is not ILocalReferenceOperation test ||
                    !Same(test.Local,variable) || Argument(probe.Arguments,"name")?.Syntax is not InterpolatedStringExpressionSyntax name ||
                    name.Contents.Count!=2 || name.Contents[0] is not InterpolatedStringTextSyntax title ||
                    name.Contents[1] is not InterpolationSyntax { AlignmentClause:null,FormatClause:null } part ||
                    with.Initializer.Expressions.Count!=1 ||
                    with.Initializer.Expressions[0] is not AssignmentExpressionSyntax assignment ||
                    CompilerFacts.Symbol(model,assignment.Left).Symbol is not IPropertySymbol property ||
                    property.Name!="ProbeTitle" || !Same(property.ContainingType,familyType))continue;
                bool ProbeName(ExpressionSyntax expression) => Typed(expression) is IPropertyReferenceOperation
                {
                    Property:{ Name:"Name" },
                    Instance:IPropertyReferenceOperation { Property:{ Name:"Method",ContainingType.SpecialType:SpecialType.System_Delegate },
                        Instance:ILocalReferenceOperation local }
                } && Same(local.Local,variable);
                string prefix=owner.ContainingType.Name+"."+owner.Name+".";
                if(title.TextToken.ValueText!=prefix || !ProbeName(part.Expression) || !ProbeName(assignment.Right))continue;
                var leaves=init.ElementValues.Select(Delegated).ToArray();
                if(leaves.Any(leaf=>leaf==null || !leaf.ReturnsVoid) ||
                    leaves.OfType<IMethodSymbol>().Distinct(SymbolEqualityComparer.Default).Count()!=leaves.Length)continue;
                foreach(var leaf in leaves.OfType<IMethodSymbol>())
                {
                    var uses=References(leaf).ToArray();
                    if(uses.Length!=1 || uses[0].SyntaxTree!=body.SyntaxTree || !init.Syntax.Span.Contains(uses[0].Span))continue;
                    var sources=inputs.Append(wrap.Syntax.SyntaxTree).Append(body.SyntaxTree).Distinct()
                        .ToDictionary(tree=>Path.GetRelativePath(root,tree.FilePath),tree=>Hash(tree.GetText().ToString()));
                    yield return new{suite,owner=SymbolId(owner),method=SymbolId(leaf),name=prefix+leaf.Name,sources};
                }
            }
        }
    }
}
// A method-group argument owns a preparation only if a local function
// executes that Action once, directly, and neither symbol escapes.
IEnumerable<object> LocalCallbackBindings()
{
    var action=compilation.GetTypeByMetadataName("System.Action");
    var situation=scenarioType?.GetTypeMembers("Situation").Single();
    var load=situation?.GetMembers("LoadTimeline").OfType<IMethodSymbol>().Single();
    var define=situation?.GetMembers("DefineTimeline").OfType<IMethodSymbol>().Single();
    var register=situation?.GetMembers("RegisterRecipes").OfType<IMethodSymbol>().Single()
        .DeclaringSyntaxReferences.Single().GetSyntax() as MethodDeclarationSyntax;
    var registryLocal=register?.Body?.Statements.FirstOrDefault() is LocalDeclarationStatementSyntax declaration
        && declaration.Declaration.Variables.Count==1
        ? CompilerFacts.Model(compilation,declaration.SyntaxTree).GetDeclaredSymbol(declaration.Declaration.Variables[0]) : null;
    var registrations=register?.Body?.Statements.OfType<ExpressionStatementSyntax>()
        .Select(statement=>Typed(statement.Expression)).OfType<IInvocationOperation>()
        .Where(call=>call.TargetMethod.Name=="Add" && call.Instance is ILocalReferenceOperation local &&
            Same(local.Local,registryLocal) && call.Arguments.Length==2 && Literal(call.Arguments[0].Value)!=null)
        .ToLookup(call=>Literal(call.Arguments[0].Value));
    object? Restored(IMethodSymbol leaf)
    {
        if(leaf.DeclaringSyntaxReferences.SingleOrDefault()?.GetSyntax() is not MethodDeclarationSyntax { Body:{ } body })
            return null;
        var first=body.Statements.SkipWhile(statement=>statement is LocalDeclarationStatementSyntax local &&
            local.Modifiers.Any(SyntaxKind.ConstKeyword)).FirstOrDefault();
        if(first is not ExpressionStatementSyntax { Expression:AssignmentExpressionSyntax {
                Left:DeclarationExpressionSyntax, Right:InvocationExpressionSyntax read } } ||
            Typed(read) is not IInvocationOperation input || !Same(input.TargetMethod.OriginalDefinition,load) ||
            Argument(input.Arguments,"original")?.ConstantValue is not { HasValue:true,Value:null } ||
            Argument(input.Arguments,"startGameplay")?.ConstantValue is not { HasValue:true,Value:bool startGameplay } ||
            Literal(Argument(input.Arguments,"id")) is not {} recipe ||
            body.DescendantNodes().OfType<InvocationExpressionSyntax>().Count(call=>
                Typed(call) is IInvocationOperation op && Same(op.TargetMethod.OriginalDefinition,load))!=1 ||
            registrations?[recipe].ToArray() is not { Length:1 } entries ||
            Unconverted(entries[0].Arguments[1].Value) is not IInvocationOperation creator ||
            !Same(creator.TargetMethod.OriginalDefinition,define) ||
            !Same(creator.TargetMethod.TypeArguments[0],input.TargetMethod.TypeArguments[0]) ||
            Literal(Argument(creator.Arguments,"id"))!=recipe ||
            Argument(creator.Arguments,"original")?.ConstantValue is not { HasValue:true,Value:null } ||
            creator.Arguments.Any(arg=>arg.Parameter?.Name is ("captureFromCaller" or "markerCapture" or "inheritedCapture") &&
                arg.Value.ConstantValue is not { HasValue:true,Value:false }))return null;
        var sources=new[]{register!.SyntaxTree,load!.DeclaringSyntaxReferences.Single().SyntaxTree,
                          define!.DeclaringSyntaxReferences.Single().SyntaxTree}.Distinct()
            .ToDictionary(tree=>Path.GetRelativePath(root,tree.FilePath),tree=>Hash(tree.GetText().ToString()));
        return new{recipe,startGameplay,sources};
    }
    foreach(var tree in trees.Where(t=>Path.GetDirectoryName(t.FilePath)==tests))
    {
        var model=CompilerFacts.Model(compilation,tree);
        foreach(var outer in CompilerFacts.Tree(tree).Methods)
        {
            if(outer.Body is not {} body || model.GetDeclaredSymbol(outer) is not { IsStatic:true,Parameters.Length:0 } owner)continue;
            foreach(var statement in body.Statements.OfType<ExpressionStatementSyntax>())
            {
                if(statement.Expression is not InvocationExpressionSyntax call || Typed(call) is not IInvocationOperation invocation ||
                    invocation.TargetMethod is not { MethodKind:MethodKind.LocalFunction } wrapper ||
                    wrapper.DeclaringSyntaxReferences.SingleOrDefault()?.GetSyntax() is not LocalFunctionStatementSyntax { Body:{ } local } ||
                    local.Parent?.Parent!=body || References(wrapper).Any(use=>Whole(use).Parent is not InvocationExpressionSyntax invoke ||
                        invoke.Expression!=Whole(use) || invoke.Parent is not ExpressionStatementSyntax direct || direct.Parent!=body))continue;
                if(!StraightPrefix(body,statement))continue;
                var parameters=wrapper.Parameters.Where(p=>Same(p.Type,action)).ToArray();
                if(parameters.Length!=1 || parameters[0].RefKind!=RefKind.None)continue;
                var parameter=parameters[0];
                var first=local.Statements.FirstOrDefault();
                if(first is TryStatementSyntax { Finally:null } handled)first=handled.Block.Statements.FirstOrDefault();
                if(first is not ExpressionStatementSyntax { Expression:InvocationExpressionSyntax execute } ||
                    Typed(execute) is not IInvocationOperation { Instance:IParameterReferenceOperation reference } dispatch ||
                    dispatch.TargetMethod.MethodKind!=MethodKind.DelegateInvoke || !Same(reference.Parameter,parameter) ||
                    !References(parameter).SequenceEqual(execute.DescendantNodes().OfType<IdentifierNameSyntax>().Where(n=>Same(CompilerFacts.Symbol(model,n).Symbol,parameter))))continue;
                var argument=Argument(invocation.Arguments,parameter.Name);
                if(Delegated(argument) is not { ReturnsVoid:true } leaf || !Same(leaf.ContainingType,owner.ContainingType))continue;
                var uses=References(leaf).ToArray();
                if(uses.Length!=1 || !argument!.Syntax.Span.Contains(uses[0].Span) || uses[0].SyntaxTree!=tree)continue;
                yield return new{owner=SymbolId(owner),method=SymbolId(leaf),anchor=call.ToString(),line=Line(call),
                    path=Path.GetRelativePath(root,tree.FilePath),sourceSha256=Hash(tree.GetText().ToString()),restored=Restored(leaf)};
            }
        }
    }
}

// A directly dispatched, fixed int foreach owns one exact member per
// literal value. Other statements cannot skip, repeat or mutate that call.
IEnumerable<object> LiteralLoopBindings()
{
    foreach(var tree in trees.Where(t=>Path.GetDirectoryName(t.FilePath)==tests))
    {
        var model=CompilerFacts.Model(compilation,tree);
        foreach(var outer in CompilerFacts.Tree(tree).Methods)
        {
            if(outer.Body is not {} body || model.GetDeclaredSymbol(outer) is not { IsStatic:true,Parameters.Length:0 } owner)continue;
            foreach(var loop in body.Statements.OfType<ForEachStatementSyntax>())
            {
                if(loop.Statement is not BlockSyntax group || model.GetDeclaredSymbol(loop) is not { Type.SpecialType:SpecialType.System_Int32 } variable ||
                    Unconverted(Typed(loop.Expression)) is not IArrayCreationOperation { Initializer:{ } init } ||
                    !StraightPrefix(body,loop))continue;
                var values=init.ElementValues.Where(v=>v.ConstantValue.HasValue).Select(v=>v.ConstantValue.Value).OfType<int>().ToArray();
                if(values.Length==0 || values.Length!=init.ElementValues.Length || values.Distinct().Count()!=values.Length)continue;
                var calls=group.Statements.Select(s=>(s as ExpressionStatementSyntax)?.Expression).Select(Typed).OfType<IInvocationOperation>().ToArray();
                if(calls.Length!=group.Statements.Count || calls.Any(c=>!Same(c.TargetMethod.ContainingType,owner.ContainingType) ||
                    c.TargetMethod is not { IsStatic:true,ReturnsVoid:true,Parameters.Length:1 } || c.Arguments.Length!=1 ||
                    c.Arguments[0].Parameter?.RefKind!=RefKind.None || Unconverted(c.Arguments[0].Value) is not ILocalReferenceOperation r ||
                    !Same(r.Local,variable)))continue;
                foreach(var call in calls)
                {
                    var uses=References(call.TargetMethod).ToArray();
                    if(uses.Length!=1 || uses[0].SyntaxTree!=tree || !call.Syntax.Span.Contains(uses[0].Span))continue;
                    yield return new{owner=SymbolId(owner),method=SymbolId(call.TargetMethod),anchor=call.Syntax.ToString(),line=Line(call.Syntax),
                        values,path=Path.GetRelativePath(root,tree.FilePath),sourceSha256=Hash(tree.GetText().ToString())};
                }
            }
        }
    }
}
// Bind the observed predicate to the actual typed parameter values. Names
// that require branches, computed components or mutation stay unresolved.
object? InheritedPredicate(SemanticModel model,BlockSyntax body,IMethodSymbol method)
{
    if(method.Parameters.Length==0 || method.Parameters[0].Type.ToDisplayString()!="Crossing.Duel")
        return null;
    var observations=CompilerFacts.Calls(body).Where(call=>Method(model,call) is { Name:"ObserveOutcome" } observed &&
        observed.ContainingType.ToDisplayString()=="Crossing.Scenario").ToArray();
    if(observations.Length!=1 || observations[0].Parent is not ExpressionStatementSyntax statement ||
       statement.Parent!=body || HasSkippingStatement(body.Statements.TakeWhile(st=>st!=statement)) ||
       body.DescendantNodes(n=>n is not (LocalFunctionStatementSyntax or AnonymousFunctionExpressionSyntax))
           .Any(n=>n is GotoStatementSyntax or LabeledStatementSyntax) ||
       observations[0].ArgumentList.Arguments.FirstOrDefault() is not ArgumentSyntax {NameColon:null} argument ||
       CompilerFacts.Operation(model,observations[0]) is not IInvocationOperation emitted ||
       Argument(emitted.Arguments,"casePrefix")?.ConstantValue is not { HasValue:true } prefix ||
       prefix.Value is not (null or string))
        return null;
    var flow=CompilerFacts.Flow(model,body.Statements.First(),body.Statements.Last());
    if(flow?.Succeeded!=true)return null;
    var expression=argument.Expression;
    if(CompilerFacts.Symbol(model,expression).Symbol is ILocalSymbol local)
    {
        if(local.DeclaringSyntaxReferences.SingleOrDefault()?.GetSyntax() is not VariableDeclaratorSyntax {Initializer:{} initializer} ||
           CompilerFacts.Flow(model,body.Statements.First(),body.Statements.Last())?.WrittenInside.Count(s=>Same(s,local))!=1 ||
           CompilerFacts.Names(body).Any(name=>Same(CompilerFacts.Symbol(model,name).Symbol,local) &&
               name.Parent is not ArgumentSyntax { RefKindKeyword.RawKind:0 } && name.Parent is not InterpolationSyntax))
            return null;
        expression=initializer.Value;
    }
    if(expression is not InterpolatedStringExpressionSyntax interpolated)return null;
    var parts=new List<object>();
    foreach(var part in interpolated.Contents)
    {
        if(part is InterpolatedStringTextSyntax text)
            parts.Add(new {literal=text.TextToken.ValueText,parameter=(string?)null});
        else if(part is InterpolationSyntax {AlignmentClause:null,FormatClause:null} item)
        {
            if(model.GetConstantValue(item.Expression) is {HasValue:true,Value:string value})
                parts.Add(new {literal=value,parameter=(string?)null});
            else if(CompilerFacts.Symbol(model,item.Expression).Symbol is IParameterSymbol parameter &&
                    Same(parameter.ContainingSymbol,method) && parameter.Ordinal>0 &&
                    (parameter.Type.SpecialType is SpecialType.System_Int32 or SpecialType.System_Boolean || parameter.Type.TypeKind==TypeKind.Enum) &&
                    !flow.WrittenInside.Any(symbol=>Same(symbol,parameter)))
                parts.Add(new {literal=(string?)null,parameter=parameter.Name});
            else return null;
        }
        else return null;
    }
    return new { parts=parts.ToArray(), casePrefix=prefix.Value };
}
foreach(var tree in trees.Where(t=>Path.GetDirectoryName(t.FilePath)==tests))
{
    var model=CompilerFacts.Model(compilation,tree); var text=tree.GetText();
    foreach(var method in CompilerFacts.Tree(tree).Methods)
    {
        if(method.Body is {} operationBody && method.Modifiers.Any(SyntaxKind.InternalKeyword) &&
           !method.Modifiers.Any(SyntaxKind.StaticKeyword) && model.GetDeclaredSymbol(method) is { } operation &&
           operation.ContainingType.ToDisplayString()=="Crossing.Duel" && operation.ReturnType.SpecialType is SpecialType.System_Int32 or SpecialType.System_Void &&
           operation.Parameters.All(p=>p.RefKind==RefKind.None && IsSimple(p.Type)) &&
           CompilerFacts.Creations(operationBody).Count(o=>o.Type.ToString()=="Scenario.Edit")==1)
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
            var calls=CompilerFacts.Calls(body).Select(call=>new {name=Method(model,call)?.Name,type=Method(model,call)?.ContainingType.ToDisplayString(),anchor=call.ToString(),line=Line(call),supported=SupportedCall(model,call)}).ToArray();
            methodInventory.Add(new {name=method.Identifier.ValueText,declaringType=declaration.ContainingType.ToDisplayString(),path=Path.GetRelativePath(root,tree.FilePath),line=Line(method),anchorSha256=Hash(method.ToString()),parameters=declaration.Parameters.Select(p=>new {name=p.Name,type=p.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)}),
                parameterKinds=declaration.Parameters.Select(p=>p.Type.TypeKind.ToString()),
                inheritedPredicate=InheritedPredicate(model,body,declaration),
                callers=callers.TryGetValue(declaration,out var foundCallers)?foundCallers:new List<object>(),
                openingCalls=calls.Where(c=>openings.Contains(c.name??"")).Select(c=>new {c.name,c.type,c.anchor,c.line}),
                fixtureCalls=calls.Where(c=>c.supported).Select(c=>new {c.name,c.type,c.anchor,c.line})});
        }
        // Extract exact independent fresh-world loop bodies; observations
        // alone do not establish safe phase aliases or retire source assertions.
        foreach(var block in CompilerFacts.Blocks(body))
        {
            if(block.Parent is not (ForEachStatementSyntax or ForStatementSyntax))continue;
            if(block.Statements.Count==0)continue;
            var flow=CompilerFacts.Flow(model,block.Statements.First(),block.Statements.Last());
            if(flow?.Succeeded!=true)continue;
            var worlds=block.Statements.OfType<LocalDeclarationStatementSyntax>()
                .SelectMany(st=>st.Declaration.Variables)
                .Where(v=>model.GetDeclaredSymbol(v) is ILocalSymbol l && l.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)=="global::Crossing.Duel")
                .Select(v=>new{variable=v.Identifier.ValueText,source=v.Initializer?.Value.ToString(),
                    opening=v.Initializer?.Value is InvocationExpressionSyntax call && Method(model,call) is {} target ? target.ToDisplayString():null})
                .Where(v=>v.opening!=null).ToArray();
            if(worlds.Length==0)continue;
            string Header(SyntaxNode n)=>n switch
            {
                ForEachStatementSyntax f=>f.ToString().Split('\n')[0].Trim(),
                ForStatementSyntax f=>f.ToString().Split('\n')[0].Trim(),
                _=>throw new InvalidOperationException()
            };
            var enclosing=block.Ancestors().Where(n=>n is ForEachStatementSyntax or ForStatementSyntax).Reverse().Select(Header).ToArray();
            var jumps=block.DescendantNodes().Where(n=>n is ContinueStatementSyntax or BreakStatementSyntax or ReturnStatementSyntax or GotoStatementSyntax)
                .Select(n=>new{kind=n.Kind().ToString(),offset=n.SpanStart-block.SpanStart,anchor=n.ToString(),target=n.Ancestors().FirstOrDefault(x=>x is ForEachStatementSyntax or ForStatementSyntax or WhileStatementSyntax or DoStatementSyntax or SwitchStatementSyntax)==block.Parent}).ToArray();
            loopDomains.Add(new{path=Path.GetRelativePath(root,tree.FilePath),method=method.Identifier.ValueText,
                declaringType=declaration?.ContainingType.ToDisplayString(),line=Line(block),anchor=block.ToFullString(),
                anchorSha256=Hash(block.ToFullString()),methodSha256=Hash(method.ToString()),enclosing,worlds,jumps,
                inputs=flow.DataFlowsIn.Select(sym=>new{name=sym.Name,type=Type(sym),
                    declaration=sym.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax().ToString(),scalar=sym is ILocalSymbol l && IsSimple(l.Type)}),
                liveOut=flow.DataFlowsOut.Select(sym=>new{name=sym.Name,type=Type(sym)})});
        }
        // Fresh factory-return frontier inside arbitrary nested
        // statement blocks. The next mutation selects the world through
        // compiler symbol identity; multiple worlds are not merged.
        foreach(var phase in CompilerFacts.Blocks(body,true))
        {
            var stmts=phase.Statements;
            for(int idx=0;idx<stmts.Count-1;idx++)
            {
                var prior=stmts[idx];var next=stmts[idx+1];
                var targetGames=new HashSet<ISymbol>(SymbolEqualityComparer.Default);
                string? factory=null;
                if(prior is LocalDeclarationStatementSyntax or ExpressionStatementSyntax)
                {
                    var declared=CompilerFacts.Flow(model,prior)?.VariablesDeclared.OfType<ILocalSymbol>()
                        .Where(l=>l.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)=="global::Crossing.Duel").ToArray() ?? Array.Empty<ILocalSymbol>();
                    var openCalls=CompilerFacts.Calls(prior,true)
                        .Where(call=>Opener(model,call) is {} m && m.ContainingType.ToDisplayString()=="Crossing.DuelChecks" &&
                        readyOpenings.Contains(m.Name) &&
                        ReturnsGame(m.ReturnType) && FixedSoloMode(model,call)).ToArray();
                    if(declared.Length==1 && openCalls.Length==1)
                    {
                        targetGames.Add(declared[0]);factory=Opener(model,openCalls[0])!.Name;
                    }
                }
                // Explicit paired Ready is allowed only as the exact
                // immediate admission of a newly opened ordinary world.
                if(factory==null && idx>0 && prior is ExpressionStatementSyntax {Expression:InvocationExpressionSyntax assertion} &&
                    Method(model,assertion)?.Name=="Require" && assertion.ArgumentList.Arguments.Count>=1)
                {
                    var priorFlow=CompilerFacts.Flow(model,stmts[idx-1]);
                    var declared=priorFlow?.VariablesDeclared.OfType<ILocalSymbol>().Where(l=>l.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)=="global::Crossing.Duel").ToArray() ?? Array.Empty<ILocalSymbol>();
                    var open=stmts[idx-1].DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>().Where(call=>Method(model,call) is {} m &&
                        m.ContainingType.ToDisplayString()=="Crossing.Scenario" && m.Name=="Open" && FixedSoloMode(model,call)).ToArray();
                    if(declared.Length==1 && open.Length==1)
                    {
                        var g=declared[0];
                        IEnumerable<ExpressionSyntax> Terms(ExpressionSyntax e) => e is BinaryExpressionSyntax binary && binary.IsKind(SyntaxKind.LogicalAndExpression)
                            ? Terms(binary.Left).Concat(Terms(binary.Right)) : new[]{e};
                        var terms=Terms(assertion.ArgumentList.Arguments[0].Expression).ToArray();var seats=new List<int>();bool valid=true;
                        foreach(var term in terms)
                        {
                            if(term is InvocationExpressionSyntax ready && Method(model,ready)?.Name=="Apply" &&
                                ready.Expression is MemberAccessExpressionSyntax member && SymbolEqualityComparer.Default.Equals(CompilerFacts.Symbol(model,member.Expression).Symbol,g) &&
                                ready.ArgumentList.Arguments.Count==2 && model.GetConstantValue(ready.ArgumentList.Arguments[0].Expression) is {HasValue:true,Value:int seat} &&
                                CompilerFacts.Symbol(model,ready.ArgumentList.Arguments[1].Expression).Symbol is {} order && order.Name=="Ready")
                                seats.Add(seat);
                            else if(term is MemberAccessExpressionSyntax allReady && allReady.Name.Identifier.ValueText=="AllActiveSeatsReady" &&
                                SymbolEqualityComparer.Default.Equals(CompilerFacts.Symbol(model,allReady.Expression).Symbol,g)){}
                            else valid=false;
                        }
                        if(valid && seats.SequenceEqual(new[]{0,1})) {targetGames.Add(g);factory="ordinary-paired-ready";}
                    }
                }
                if(targetGames.Count!=1 || factory==null)continue;
                var gameSymbol=targetGames.Single();
                if(model.LookupSymbols(next.SpanStart,name:gameSymbol.Name).Count(sym=>SymbolEqualityComparer.Default.Equals(sym,gameSymbol))!=1)continue;
                var flow=CompilerFacts.Flow(model,stmts.First(),prior);if(flow?.Succeeded!=true)continue;
                var after=stmts.Skip(idx+1).SelectMany(x=>CompilerFacts.Names(x,true)).ToArray();
                var symbols=after.Select(n=>CompilerFacts.Symbol(model,n).Symbol).Where(sym=>sym is ILocalSymbol || sym is IParameterSymbol)
                    .Distinct(SymbolEqualityComparer.Default).Where(sym=>sym!=null && !SymbolEqualityComparer.Default.Equals(sym,gameSymbol) &&
                      model.LookupSymbols(next.SpanStart,name:sym!.Name).Any(x=>SymbolEqualityComparer.Default.Equals(x,sym)) &&
                      (sym is IParameterSymbol || sym!.DeclaringSyntaxReferences.Any(r=>r.Span.Start<prior.Span.End))).ToArray();
                var fields=new List<object>();var omitted=new List<object>();var usedNames=new HashSet<string>();
                void Flatten(string name,string expr,ITypeSymbol ty)
                {
                    if(ty is INamedTypeSymbol tuple && tuple.IsTupleType){foreach(var e in tuple.TupleElements)Flatten(name+Upper(e.Name),expr+"."+e.Name,e.Type);}
                    else if(usedNames.Add(name))fields.Add(new{name,type=ScalarType(ty),expression=expr});
                    else omitted.Add(new{name,reason="colliding scalar projection"});
                }
                foreach(var sym in symbols)
                {
                    if(sym==null)continue;var ty=sym is ILocalSymbol l?l.Type:((IParameterSymbol)sym).Type;
                    if(IsSimple(ty)){Flatten(Upper(sym.Name),sym.Name,ty);continue;}
                    var uses=after.Where(n=>SymbolEqualityComparer.Default.Equals(CompilerFacts.Symbol(model,n).Symbol,sym)).ToArray();
                    var props=new SortedDictionary<string,ITypeSymbol>();bool pure=true;
                    foreach(var use in uses)
                    {
                        if(use.Parent is not MemberAccessExpressionSyntax member || member.Expression!=use ||
                           CompilerFacts.Type(model,member).Type is not {} mt || !IsSimple(mt) ||
                           member.Parent is AssignmentExpressionSyntax assign && assign.Left==member)
                        {pure=false;break;}
                        props[member.Name.ToString()]=mt;
                    }
                    if(pure && props.Count>0)foreach(var prop in props)Flatten(Upper(sym.Name)+Upper(prop.Key),sym.Name+"."+prop.Key,prop.Value);
                    else omitted.Add(new{name=sym.Name,reason=ty.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)});
                }
                int sourceStart=text.Lines.GetLineFromPosition(prior.SpanStart).Start;
                string anchor=text.ToString(Microsoft.CodeAnalysis.Text.TextSpan.FromBounds(sourceStart,prior.FullSpan.End));
                string token=Hash((declaration?.ToDisplayString()??method.Identifier.ValueText)+":"+prior.ToString()+":"+prior.SpanStart)[..12];
                earlyFrontiers.Add(new{factory,path=Path.GetRelativePath(root,tree.FilePath),method=method.Identifier.ValueText,declaringType=declaration?.ContainingType.ToDisplayString(),
                    site="early-"+method.Identifier.ValueText.ToLowerInvariant()+"-"+token,line=Line(prior),game=gameSymbol.Name,anchor,
                    ownerSymbol=declaration is null?null:SymbolId(declaration),sourceSha256=Hash(text.ToString()),
                    returningLocalFactory=phase.Parent is LocalFunctionStatementSyntax local && factory=="ordinary-paired-ready" &&
                        stmts.Count==3 && idx==1 && next is ReturnStatementSyntax { Expression:{} returned } &&
                        stmts[0] is LocalDeclarationStatementSyntax openedWorld && openedWorld.UsingKeyword.RawKind==0 &&
                        openedWorld.Declaration.Variables.Count==1 &&
                        openedWorld.Declaration.Variables[0].Initializer?.Value is InvocationExpressionSyntax openCall &&
                        Method(model,openCall) is { Name:"Open" } opener && opener.ContainingType.ToDisplayString()=="Crossing.Scenario" &&
                        FixedSoloMode(model,openCall) && openCall.ArgumentList.Arguments.All(a=>
                            DeferredValue(CompilerFacts.Operation(model,a.Expression))) &&
                        prior is ExpressionStatementSyntax { Expression:InvocationExpressionSyntax readyCheck } &&
                        Method(model,readyCheck) is { Name:"Require" } require && require.ContainingType.ToDisplayString()=="Crossing.DuelChecks" &&
                        require.DeclaringSyntaxReferences.SingleOrDefault()?.SyntaxTree.FilePath==Path.Combine(tests,"DuelChecks.cs") &&
                        readyCheck.ArgumentList.Arguments.Skip(1).All(a=>DeferredValue(CompilerFacts.Operation(model,a.Expression))) &&
                        Same(CompilerFacts.Symbol(model,returned).Symbol,gameSymbol) &&
                        model.GetDeclaredSymbol(local) is IMethodSymbol localFactory ? SymbolId(localFactory):null,
                    anchorSha256=Hash(anchor),outputs=fields,omitted,liveAfterCompleteWithinBlock=omitted.Count==0,
                    nextMutation=next.ToString(),enclosing=phase.Ancestors().Where(n=>n is ForEachStatementSyntax or ForStatementSyntax or ForEachVariableStatementSyntax or WhileStatementSyntax or DoStatementSyntax or LocalFunctionStatementSyntax or AnonymousFunctionExpressionSyntax)
                       .Select(n=>n.ToString().Split('\n')[0].Trim()).Reverse(),
                    qualification="earliest fresh-world frontier; source admission/phase proof still required"});
            }
        }
        // Exact per-world observation points inside arbitrary nested
        // statement blocks. The next mutation selects the world through
        // compiler symbol identity; multiple worlds are not merged.
        foreach(var phase in CompilerFacts.Blocks(body,true))
        {
            var stmts=phase.Statements;
            for(int idx=0;idx<stmts.Count-1;idx++)
            {
                var prior=stmts[idx];var next=stmts[idx+1];
                if(prior is not ExpressionStatementSyntax { Expression:InvocationExpressionSyntax assertion } ||
                    Method(model,assertion)?.Name!="Require")continue;
                if(next is not (LocalDeclarationStatementSyntax or ExpressionStatementSyntax))continue;
                var targetGames=new HashSet<ISymbol>(SymbolEqualityComparer.Default);
                foreach(var call in CompilerFacts.Calls(next,true))
                {
                    var target=Method(model,call);if(target==null)continue;
                    ISymbol? game=null;
                    if(target.ContainingType.ToDisplayString()=="Crossing.Duel" && call.Expression is MemberAccessExpressionSyntax access &&
                       (target.Name is "Apply" or "Step" || SupportedCall(model,call)))
                        game=CompilerFacts.Symbol(model,access.Expression).Symbol;
                    else if(target.Name is "Order" or "Advance" or "March" or "Until")
                        game=call.ArgumentList.Arguments.Select(a=>CompilerFacts.Symbol(model,a.Expression).Symbol)
                          .FirstOrDefault(sym=>sym is ILocalSymbol loc && loc.Type.ToDisplayString()=="Crossing.Duel" || sym is IParameterSymbol par && par.Type.ToDisplayString()=="Crossing.Duel");
                    if(game is ILocalSymbol || game is IParameterSymbol)targetGames.Add(game);
                }
                if(targetGames.Count!=1)continue;
                var gameSymbol=targetGames.Single();
                if(model.LookupSymbols(prior.Span.End,name:gameSymbol.Name).Count(sym=>SymbolEqualityComparer.Default.Equals(sym,gameSymbol))!=1)continue;
                var flow=CompilerFacts.Flow(model,stmts.First(),prior);if(flow?.Succeeded!=true)continue;
                var after=stmts.Skip(idx+1).SelectMany(x=>CompilerFacts.Names(x,true)).ToArray();
                var symbols=after.Select(n=>CompilerFacts.Symbol(model,n).Symbol).Where(sym=>sym is ILocalSymbol || sym is IParameterSymbol)
                    .Distinct(SymbolEqualityComparer.Default).Where(sym=>sym!=null && !SymbolEqualityComparer.Default.Equals(sym,gameSymbol) &&
                      model.LookupSymbols(prior.Span.End,name:sym!.Name).Any(x=>SymbolEqualityComparer.Default.Equals(x,sym)) &&
                      (sym is IParameterSymbol || sym!.DeclaringSyntaxReferences.Any(r=>r.Span.Start<prior.SpanStart))).ToArray();
                var fields=new List<object>();var omitted=new List<object>();var usedNames=new HashSet<string>();
                void Flatten(string name,string expr,ITypeSymbol ty)
                {
                    if(ty is INamedTypeSymbol tuple && tuple.IsTupleType){foreach(var e in tuple.TupleElements)Flatten(name+Upper(e.Name),expr+"."+e.Name,e.Type);}
                    else if(usedNames.Add(name))fields.Add(new{name,type=ScalarType(ty),expression=expr});
                    else omitted.Add(new{name,reason="colliding scalar projection"});
                }
                foreach(var sym in symbols)
                {
                    if(sym==null)continue;var ty=sym is ILocalSymbol l?l.Type:((IParameterSymbol)sym).Type;
                    if(IsSimple(ty)){Flatten(Upper(sym.Name),sym.Name,ty);continue;}
                    var uses=after.Where(n=>SymbolEqualityComparer.Default.Equals(CompilerFacts.Symbol(model,n).Symbol,sym)).ToArray();
                    var props=new SortedDictionary<string,ITypeSymbol>();bool pure=true;
                    foreach(var use in uses)
                    {
                        if(use.Parent is not MemberAccessExpressionSyntax member || member.Expression!=use ||
                           CompilerFacts.Type(model,member).Type is not {} mt || !IsSimple(mt) ||
                           member.Parent is AssignmentExpressionSyntax assign && assign.Left==member)
                        {pure=false;break;}
                        props[member.Name.ToString()]=mt;
                    }
                    if(pure && props.Count>0)foreach(var prop in props)Flatten(Upper(sym.Name)+Upper(prop.Key),sym.Name+"."+prop.Key,prop.Value);
                    else omitted.Add(new{name=sym.Name,reason=ty.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)});
                }
                int sourceStart=text.Lines.GetLineFromPosition(prior.SpanStart).Start;
                string anchor=text.ToString(Microsoft.CodeAnalysis.Text.TextSpan.FromBounds(sourceStart,prior.FullSpan.End));
                string token=Hash((declaration?.ToDisplayString()??method.Identifier.ValueText)+":"+prior.ToString()+":"+prior.SpanStart)[..12];
                phaseMarkers.Add(new{path=Path.GetRelativePath(root,tree.FilePath),method=method.Identifier.ValueText,declaringType=declaration?.ContainingType.ToDisplayString(),
                    site="phase-"+method.Identifier.ValueText.ToLowerInvariant()+"-"+token,line=Line(prior),game=gameSymbol.Name,anchor,
                    ownerSymbol=declaration is null?null:SymbolId(declaration),sourceSha256=Hash(text.ToString()),
                    anchorSha256=Hash(anchor),outputs=fields,omitted,liveAfterCompleteWithinBlock=omitted.Count==0,
                    nextMutation=next.ToString(),enclosing=phase.Ancestors().Where(n=>n is ForEachStatementSyntax or ForStatementSyntax or ForEachVariableStatementSyntax or WhileStatementSyntax or DoStatementSyntax or LocalFunctionStatementSyntax or AnonymousFunctionExpressionSyntax)
                       .Select(n=>n.ToString().Split('\n')[0].Trim()).Reverse(),
                    qualification="observation-only exact next-world marker; earlier original assertions remain live"});
            }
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
            foreach(var local in CompilerFacts.Variables(body))
                if(model.GetDeclaredSymbol(local) is ILocalSymbol symbol && symbol.Type.ToDisplayString()=="Crossing.Duel")gameSymbols.Add(symbol);
            if(gameSymbols.Count==1)
            {
                var g=gameSymbols.Single();
                bool reassigned=body.DescendantNodes().OfType<AssignmentExpressionSyntax>().Any(a=>SymbolEqualityComparer.Default.Equals(CompilerFacts.Symbol(model,a.Left).Symbol,g));
                if(!reassigned)
                    for(int i=1;i<statements.Count-1;i++)
                    {
                        var st=statements[i]; var next=statements[i+1];
                        if(st is not ExpressionStatementSyntax {Expression:InvocationExpressionSyntax assertion} ||
                           Method(model,assertion)?.Name!="Require")continue;
                        if(next is not (ExpressionStatementSyntax or LocalDeclarationStatementSyntax))continue;
                        var mutates=CompilerFacts.Calls(next,true).Any(call=>
                        {
                            var m=Method(model,call);
                            if(m==null)return false;
                            if(m.ContainingType.ToDisplayString()=="Crossing.Duel" && call.Expression is MemberAccessExpressionSyntax access &&
                               SymbolEqualityComparer.Default.Equals(CompilerFacts.Symbol(model,access.Expression).Symbol,g))
                                return SupportedCall(model,call) || m.Name is "Apply" or "Step";
                            return m.Name is "Order" or "Advance" or "March" or "Until" &&
                                call.ArgumentList.Arguments.Any(a=>SymbolEqualityComparer.Default.Equals(CompilerFacts.Symbol(model,a.Expression).Symbol,g));
                        });
                        if(!mutates)continue;
                        var flow=CompilerFacts.Flow(model,statements[0],st);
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
                            bool used=CompilerFacts.Names(body).Any(n=>n.SpanStart>st.Span.End && SymbolEqualityComparer.Default.Equals(CompilerFacts.Symbol(model,n).Symbol,symbol));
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
        // An unchanged suffix with its own timing boundary must start it
        // itself. Resolve the compiler symbols even for qualified calls.
        bool startGameplay=!CompilerFacts.Calls(body).Any(call=>GameplayBoundary(Method(model,call)));
        var opened = new List<ISymbol>(); var fixtures=0; var readyFrontier=false; string? openingFactory=null;
        var methodSymbol=model.GetDeclaredSymbol(method);
        bool inherited=methodSymbol?.Parameters.Length>0 && methodSymbol.Parameters[0].Type.ToDisplayString()=="Crossing.Duel";
        if(inherited)opened.Add(methodSymbol!.Parameters[0]);
        for(int i=0;i<statements.Count-1;i++)
        {
            var st=statements[i];
            // Only an exact top-level contiguous prefix is a rewrite candidate.
            if(st is not (LocalDeclarationStatementSyntax or ExpressionStatementSyntax))break;
            var calls=CompilerFacts.Calls(st,true).ToArray();
            bool failed=false;
            foreach(var c in calls)
            {
                var name=Opener(model,c);
                if(name==null || GameplayBoundary(name)){failed=true;break;}
                // An unrecognized factory may hide a staged or impure world.
                if(name.ContainingType.ToDisplayString()=="Crossing.DuelChecks" && ReturnsGame(name.ReturnType) && !openings.Contains(name.Name)){failed=true;break;}
                if(SupportedMethod(name) && !SupportedCall(model,c)){failed=true;break;}
                if(name.Name is "Require" or "Assert" or "Until" or "Probe" or "CaptureCheckpoint" or "Fork" or "Staged" or "Step"){failed=true;break;}
                if(name.ContainingType.ToDisplayString()=="Crossing.Duel" && name.ReturnsVoid && !SupportedCall(model,c)){failed=true;break;}
                if(name.ContainingType.ToDisplayString()=="Crossing.Duel" && name.Name.StartsWith("Stage") && !SupportedCall(model,c)){failed=true;break;}
                if(!SupportedCall(model,c) && name.DeclaringSyntaxReferences.Any(r=>r.SyntaxTree.FilePath.StartsWith(tests) && CompilerFacts.Creations(r.GetSyntax()).Any(o=>o.Type.ToString()=="Scenario.Edit"))){failed=true;break;}
                if(!openings.Contains(name.Name) && name.Name is not ("Order" or "Preset" or "CapacityRules" or "CapacityStart") && !SupportedCall(model,c) &&
                    name.DeclaringSyntaxReferences.Any(r=>r.SyntaxTree.FilePath.StartsWith(tests) && CompilerFacts.Calls(r.GetSyntax()).Any(x=>x.Expression.ToString() is "Require" or "Assert"))){failed=true;break;}
                if(openings.Contains(name.Name) && ReturnsGame(name.ReturnType))
                {
                    if(!FixedSoloMode(model,c)){failed=true;break;}
                    ISymbol? decl=null;
                    if(c.Parent is EqualsValueClauseSyntax init && init.Parent is VariableDeclaratorSyntax varDecl)
                        decl=model.GetDeclaredSymbol(varDecl);
                    else if(c.Parent is AssignmentExpressionSyntax assign && assign.Right==c)
                    {
                        var matches=(CompilerFacts.Flow(model,st)?.VariablesDeclared ?? System.Collections.Immutable.ImmutableArray<ISymbol>.Empty)
                            .OfType<ILocalSymbol>().Where(x=>x.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)=="global::Crossing.Duel").ToArray();
                        if(matches.Length==1)decl=matches[0];
                    }
                    if(decl==null){failed=true;break;}
                    opened.Add(decl);openingFactory=name.Name;
                    if(name.Name is "CapacityGame" or "ScaleBattle" or "AdminEconomy"){failed=true;break;}
                    readyFrontier=readyOpenings.Contains(name.Name);
                }
                if(SupportedCall(model,c) && name.ContainingType.ToDisplayString()=="Crossing.Duel" && c.Expression is MemberAccessExpressionSyntax access)
                {
                    // All semantic fixture calls must operate on our single known world.
                    if(opened.Count!=1 || !SymbolEqualityComparer.Default.Equals(CompilerFacts.Symbol(model,access.Expression).Symbol,opened[0])){failed=true;break;}
                    fixtures++;
                }
            }
            if(failed || opened.Count>1)break;
            bool factoryCut=(readyFrontier && calls.Any(c=>Opener(model,c) is {} factory && openings.Contains(factory.Name) && ReturnsGame(factory.ReturnType))) || (opened.Count==1 && openingFactory=="Open" && calls.Count(c=>Method(model,c)?.Name=="CapacityStart")==1);
            if(opened.Count!=1 || (!factoryCut && (fixtures==0 || !calls.Any(c=>SupportedCall(model,c)))))continue;
            var flow=CompilerFacts.Flow(model,statements[0],st);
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
                if(symbol is ILocalSymbol && !flow.VariablesDeclared.Contains(symbol,SymbolEqualityComparer.Default))continue;
                if(SymbolEqualityComparer.Default.Equals(symbol,opened[0]))continue;
                if(symbol is not ILocalSymbol local){invalid.Add(symbol.Name+":"+Type(symbol));continue;}
                var suffix=CompilerFacts.Names(body).Where(n=>n.SpanStart>st.Span.End && SymbolEqualityComparer.Default.Equals(CompilerFacts.Symbol(model,n).Symbol,local)).ToArray();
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
                            c.ArgumentList.Arguments.Any(a=>a.Expression is IdentifierNameSyntax id && id.Identifier.ValueText==local.Name && SymbolEqualityComparer.Default.Equals(CompilerFacts.Symbol(model,id).Symbol,local)))) &&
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
                    if(current==n || current is not ExpressionSyntax expression || CompilerFacts.Type(model,expression).Type is not { } ty || !IsSimple(ty)){pure=false;break;}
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
                    var suffix=CompilerFacts.Names(body).Where(n=>n.SpanStart>st.Span.End && SymbolEqualityComparer.Default.Equals(CompilerFacts.Symbol(model,n).Symbol,parameter)).ToArray();
                    if(suffix.Length==0)continue;
                    if(!IsSimple(parameter.Type)){invalid.Add(parameter.Name+":"+parameter.Type.ToDisplayString());continue;}
                    // Original parameter values must survive arbitrary caller
                    // geometry; restore from typed capture, not recomputation.
                    bindings.Add(new {local=parameter.Name,expression=Project(Upper(parameter.Name),parameter.Name,parameter.Type)});
                }
            }
            string prefix=text.ToString(Microsoft.CodeAnalysis.Text.TextSpan.FromBounds(sourceStart,st.FullSpan.End));
            string header=text.ToString(Microsoft.CodeAnalysis.Text.TextSpan.FromBounds(sourceStart,body.OpenBraceToken.FullSpan.End));
            all.Add(new {path=Path.GetRelativePath(root,tree.FilePath),method=method.Identifier.ValueText,parameters=method.ParameterList.Parameters.Select(p=>new{name=p.Identifier.ValueText,type=p.Type?.ToString()}),line=Line(method),cutLine=Line(st),game=opened[0].Name,inherited,startGameplay,openingFactory,factoryCut,callers=methodSymbol!=null && callers.TryGetValue(methodSymbol,out var sites)?sites:new List<object>(),references=methodSymbol is { IsStatic:true } && (inherited || methodSymbol.Parameters.Length==0)?Mentions(methodSymbol):null,fixtures,live,invalid,outputs,bindings,header,declaringType=model.GetDeclaredSymbol(method)?.ContainingType.ToDisplayString(),sourceSha256=Hash(text.ToString()),prefixSha256=Hash(prefix),prefix,qualification=invalid.Count==0?"typed-liveout-candidate":"unsupported-liveouts"});
        }
    }
}
Console.WriteLine(JsonSerializer.Serialize(new{schema=1,parsedSources=trees.Length,compilerErrors=0,sourceAuthority,candidates=all,helpers=semanticHelpers,methods=methodInventory,markers,loopDomains,graphNodes=graphNodes.Values,graphEdges,familyRegistrations=FamilyRegistrations().ToArray(),probeRegistrations=ProbeRegistrations().ToArray(),localCallbackBindings=LocalCallbackBindings().ToArray(),literalLoopBindings=LiteralLoopBindings().ToArray(),nestedProbeBindings=NestedProbeBindings().ToArray(),phaseMarkers,earlyFrontiers},new JsonSerializerOptions{WriteIndented=true}));


// The entire analysis uses one compilation and one syntax index per tree.
// Semantic resolution and data-flow stay lazy: a source token never becomes
// an executable owner merely because its spelling resembles a method name.
static class CompilerFacts
{
    private static readonly Dictionary<SyntaxTree,SemanticModel> models = new();
    private static readonly Dictionary<SyntaxTree,TreeFacts> trees = new();
    private static readonly Dictionary<SyntaxNode,SymbolInfo> symbols = new();
    private static readonly Dictionary<SyntaxNode,TypeInfo> types = new();
    private static readonly Dictionary<SyntaxNode,IOperation?> operations = new();
    private static readonly Dictionary<(StatementSyntax,StatementSyntax),DataFlowAnalysis?> flows = new();
    internal static SemanticModel Model(CSharpCompilation compilation,SyntaxTree tree) =>
        Cached(models,tree,()=>compilation.GetSemanticModel(tree));
    internal static TreeFacts Tree(SyntaxTree tree) => Cached(trees,tree,()=>new TreeFacts(tree));
    internal static SymbolInfo Symbol(SemanticModel model,SyntaxNode node) => Cached(symbols,node,()=>model.GetSymbolInfo(node));
    internal static TypeInfo Type(SemanticModel model,SyntaxNode node) => Cached(types,node,()=>model.GetTypeInfo(node));
    internal static IOperation? Operation(SemanticModel model,SyntaxNode node) => Cached(operations,node,()=>model.GetOperation(node));
    internal static DataFlowAnalysis? Flow(SemanticModel model,StatementSyntax first,StatementSyntax? last=null) =>
        Cached(flows,(first,last??first),()=>last==null?model.AnalyzeDataFlow(first):model.AnalyzeDataFlow(first,last));
    private static V Cached<K,V>(Dictionary<K,V> index,K key,Func<V> compute) where K:notnull
    {
        if(index.TryGetValue(key,out var value))return value;
        value=compute();index.Add(key,value);return value;
    }
    internal static IEnumerable<InvocationExpressionSyntax> Calls(SyntaxNode node,bool includeSelf=false) => Within(Tree(node.SyntaxTree).Invocations,node,includeSelf);
    internal static IEnumerable<BlockSyntax> Blocks(SyntaxNode node,bool includeSelf=false) => Within(Tree(node.SyntaxTree).BlockNodes,node,includeSelf);
    internal static IEnumerable<IdentifierNameSyntax> Names(SyntaxNode node,bool includeSelf=false) => Within(Tree(node.SyntaxTree).Identifiers,node,includeSelf);
    internal static IEnumerable<VariableDeclaratorSyntax> Variables(SyntaxNode node,bool includeSelf=false) => Within(Tree(node.SyntaxTree).VariableNodes,node,includeSelf);
    internal static IEnumerable<ObjectCreationExpressionSyntax> Creations(SyntaxNode node,bool includeSelf=false) => Within(Tree(node.SyntaxTree).ObjectCreations,node,includeSelf);
    private static IEnumerable<T> Within<T>(List<T> nodes,SyntaxNode scope,bool includeSelf) where T:SyntaxNode
    {
        // One pre-order, source-sorted facts collection; a method-level query
        // visits only nodes in its own source interval.
        int lo=0,hi=nodes.Count;
        while(lo<hi){int mid=lo+(hi-lo)/2;if(nodes[mid].SpanStart<scope.SpanStart)lo=mid+1;else hi=mid;}
        for(int i=lo;i<nodes.Count && nodes[i].SpanStart<scope.Span.End;i++)
        {
            var node=nodes[i];
            if(node.Span.End<=scope.Span.End && (includeSelf || node!=scope))yield return node;
        }
    }
    internal sealed class TreeFacts:CSharpSyntaxWalker
    {
        internal readonly List<MethodDeclarationSyntax> Methods=new();
        internal readonly List<SyntaxNode> Callables=new();
        internal readonly List<InvocationExpressionSyntax> Invocations=new();
        internal readonly List<BlockSyntax> BlockNodes=new();
        internal readonly List<IdentifierNameSyntax> Identifiers=new();
        internal readonly List<VariableDeclaratorSyntax> VariableNodes=new();
        internal readonly List<ObjectCreationExpressionSyntax> ObjectCreations=new();
        internal readonly Dictionary<SyntaxNode,List<SyntaxNode>> Owned=new();
        private SyntaxNode? owner;
        internal TreeFacts(SyntaxTree tree)=>Visit(tree.GetRoot());
        public override void Visit(SyntaxNode? node)
        {
            if(node==null)return;
            if(node is MethodDeclarationSyntax or LocalFunctionStatementSyntax)
            {
                if(node is MethodDeclarationSyntax method)Methods.Add(method);
                Callables.Add(node);Owned.Add(node,new List<SyntaxNode>());
                var outer=owner;owner=node;base.Visit(node);owner=outer;return;
            }
            if(node is InvocationExpressionSyntax call)Invocations.Add(call);
            if(node is BlockSyntax block)BlockNodes.Add(block);
            if(node is IdentifierNameSyntax name)Identifiers.Add(name);
            if(node is VariableDeclaratorSyntax variable)VariableNodes.Add(variable);
            if(node is ObjectCreationExpressionSyntax creation)ObjectCreations.Add(creation);
            if(owner!=null && node is InvocationExpressionSyntax or IdentifierNameSyntax or MemberAccessExpressionSyntax)Owned[owner].Add(node);
            base.Visit(node);
        }
    }
}
