namespace Darg.Core.Platform;

// WOR-0485: the markers the seam analyzers (tools/SeamAnalyzers, SEAM002) read. They are matched by name, so Darg.Desktop
// uses these two as they are. docs/csharp-standards.md says where each goes.

/// <summary>A class that touches the outside for a feature's interface (the real thing behind the seam). Only a type marked
/// <see cref="CompositionRootAttribute"/> may build one with <c>new</c> (SEAM002); everything else takes its interface.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, Inherited = false)]
public sealed class AdapterAttribute : Attribute { }

/// <summary>A type that builds the real adapters and hands them to the features (App, MainViewModel's construction).</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, Inherited = false)]
public sealed class CompositionRootAttribute : Attribute { }
