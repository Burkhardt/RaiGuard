using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using RaiGuard.Core.Rules;
using System.Collections.Immutable;

namespace RaiGuard.Tests;

public class PitCoordinationTests
{
	[Theory]
	[InlineData("using var gate = new Mutex(false, \"JsonPitClaim-\" + pathHash);")]
	[InlineData("File.Replace(tmp, \"Person.pit\", backup);")]
	[InlineData("var target = Path.Combine(root, \"Master.flag\"); File.Move(tmp, target, true);")]
	[InlineData("using var f = new FileStream(\"A.pit\", FileMode.Open, FileAccess.ReadWrite, FileShare.None);")]
	[InlineData("var gate = new RaiFile(dir, \".cava-claim\"); gate.WriteNewDurable(token);")]
	[InlineData("var f = File.OpenRead(\"Master.flag\"); f.Lock(0, 1);")]
	public void CliRejectsCoordination(string source)
	{
		var tree = CSharpSyntaxTree.ParseText("class Example { void Save() { " + source + " } }");
		foreach (var group in new[] { "JsonPit", "CloudSync" })
		{
			var findings = RaiKeepArchitectureAnalyzer.AnalyzeSyntaxRoot(tree, groupFilter: group);
			var hit = Assert.Single(findings.Where(f => f.RuleId == "RAI026"));
			Assert.Equal(DiagnosticSeverity.Error, hit.Descriptor.DefaultSeverity);
		}
	}

	[Fact]
	public async Task RoslynChecksTheProviderAssembly()
	{
		const string source = "class Pit { void ClaimLocalTicket() { using var gate = new System.Threading.Mutex(false, \"JsonPitClaim-123\"); } }";
		var compilation = CSharpCompilation.Create("JsonPit", new[] { CSharpSyntaxTree.ParseText(source) },
			new[] { MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
				MetadataReference.CreateFromFile(typeof(System.Threading.Mutex).Assembly.Location) },
			new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
		var findings = await compilation.WithAnalyzers(ImmutableArray.Create<DiagnosticAnalyzer>(
			new RaiKeepArchitectureAnalyzer())).GetAnalyzerDiagnosticsAsync();
		Assert.Contains(findings, d => d.Id == "RAI026" && d.Severity == DiagnosticSeverity.Error);
	}

	[Fact]
	public void LocalMemoryAndUnrelatedFilesRemainValid()
	{
		var tree = CSharpSyntaxTree.ParseText("""
			class Example { void Save() {
				lock (state) { masterFlag.WriteAllText(ticket); }
				using var gate = new Mutex(false, "ThumbnailCache");
				File.Move(tmp, "export.json");
				change.WriteNewDurable(batch);
			} }
			""");
		Assert.Empty(RaiKeepArchitectureAnalyzer.AnalyzeSyntaxRoot(tree, "RAI026"));
	}
}
