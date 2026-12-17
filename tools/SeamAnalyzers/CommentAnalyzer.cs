using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace SeamAnalyzers;

// WOR-0548: CMT001, a comment in C# source (`//`, `/* */`, `///` or `/** */`). It is an error in the root .editorconfig for src/Darg.Core and
// src/Darg.Desktop, and the comments already there are counted per file in src/.editorconfig (tools/banned-baseline.ps1), so a new one
// fails the build in a file with none and fails the baseline check in a file with some. A comment is a thing the code says badly: name it or split it.
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class CommentAnalyzer : DiagnosticAnalyzer
{
    public static readonly DiagnosticDescriptor Comment = new(
        "CMT001", "No comments in source",
        "A comment is not allowed here: say it in a name, a type or a test (or in docs/)",
        "Style", DiagnosticSeverity.Warning, true);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Comment);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxTreeAction(Check);
    }

    static void Check(SyntaxTreeAnalysisContext c)
    {
        var root = c.Tree.GetRoot(c.CancellationToken);
        foreach (var t in root.DescendantTrivia(descendIntoTrivia: false))
        {
            if (t.IsKind(SyntaxKind.SingleLineCommentTrivia) || t.IsKind(SyntaxKind.MultiLineCommentTrivia)
                || t.IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia) || t.IsKind(SyntaxKind.MultiLineDocumentationCommentTrivia))
                c.ReportDiagnostic(Diagnostic.Create(Comment, Location.Create(c.Tree, t.Span)));
        }
    }
}
