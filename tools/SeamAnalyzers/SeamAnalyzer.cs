using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace SeamAnalyzers;

// WOR-0485 (from the SEA-0001 trial, docs/csharp-analyzers-research.md). Two rules that WOR-0479 states and no analyzer off the shelf expresses:
//   SEAM001  a static field a test could swap: not readonly, of a delegate or interface type (the UseGit / Capture / Reader pattern),
//            or a static AsyncLocal of one (the per-async-flow variant).
//   SEAM002  `new` of a type marked [Adapter] anywhere but a type marked [CompositionRoot].
// Attributes are matched by name; Darg.Core defines the two (Seams.cs) and Darg.Desktop uses them. SEAM001 is an error in the root
// .editorconfig with the sites that were already there counted in src/.editorconfig (tools/banned-baseline.ps1 -Rule SEAM001);
// SEAM002 is an error by default and has no baseline.
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class SeamAnalyzer : DiagnosticAnalyzer
{
    public static readonly DiagnosticDescriptor StaticHook = new(
        "SEAM001", "A static hook a test swaps is a missing interface",
        "'{0}' is a static field a test can swap: take an interface in the constructor instead",
        "Seams", DiagnosticSeverity.Warning, true);

    public static readonly DiagnosticDescriptor NewAdapter = new(
        "SEAM002", "Only the composition root builds an adapter",
        "'{0}' is an adapter: build it in the composition root and take its interface",
        "Seams", DiagnosticSeverity.Error, true);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(StaticHook, NewAdapter);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSymbolAction(CheckField, SymbolKind.Field);
        context.RegisterSymbolAction(CheckProperty, SymbolKind.Property);
        context.RegisterOperationAction(CheckNew, OperationKind.ObjectCreation);
    }

    static void CheckField(SymbolAnalysisContext c)
    {
        var f = (IFieldSymbol)c.Symbol;
        if (!f.IsStatic || f.IsConst || f.IsImplicitlyDeclared) return;
        var t = f.Type;
        var swappable = IsSwappable(t);
        var asyncLocal = t is INamedTypeSymbol n && n.Name == "AsyncLocal";
        if ((!f.IsReadOnly && swappable) || asyncLocal)
            c.ReportDiagnostic(Diagnostic.Create(StaticHook, f.Locations[0], f.ContainingType.Name + "." + f.Name));
    }

    static void CheckProperty(SymbolAnalysisContext c)
    {
        var p = (IPropertySymbol)c.Symbol;
        if (!p.IsStatic || p.IsImplicitlyDeclared || p.SetMethod is null || p.IsIndexer) return;
        if (IsSwappable(p.Type))
            c.ReportDiagnostic(Diagnostic.Create(StaticHook, p.Locations[0], p.ContainingType.Name + "." + p.Name));
    }

    static bool IsSwappable(ITypeSymbol t)
    {
        if (t.NullableAnnotation == NullableAnnotation.Annotated && t is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nn) t = nn.TypeArguments[0];
        return t.TypeKind == TypeKind.Delegate || t.TypeKind == TypeKind.Interface;
    }

    static void CheckNew(OperationAnalysisContext c)
    {
        var op = (IObjectCreationOperation)c.Operation;
        var made = op.Type;
        if (made is null || !HasAttr(made, "AdapterAttribute")) return;
        for (var s = c.ContainingSymbol; s is not null; s = s.ContainingSymbol)
            if (s is INamedTypeSymbol && HasAttr(s, "CompositionRootAttribute")) return;
        c.ReportDiagnostic(Diagnostic.Create(NewAdapter, op.Syntax.GetLocation(), made.Name));
    }

    static bool HasAttr(ISymbol s, string name)
    {
        foreach (var a in s.GetAttributes()) if (a.AttributeClass?.Name == name) return true;
        return false;
    }
}

