using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using RaiGuard.Core.Rules;

namespace RaiGuard.Tests;

public class ItemTreeNamingTests
{
	private static List<SyntaxDiagnosticFinding> Analyze(string body) =>
		RaiKeepArchitectureAnalyzer.AnalyzeSyntaxRoot(CSharpSyntaxTree.ParseText(
			"public class Sample { void Test(string itemId, string name) { " + body + " } }"), "RAI024").ToList();

	[Theory]
	[InlineData("var album = itemId[..8];")]
	[InlineData("var dir = itemId.Substring(0, 10);")]
	[InlineData("var cut = itemId.LastIndexOf('_');")]
	[InlineData("var match = ItemId().Match(itemId);")]
	[InlineData("var parts = name.Split('_'); var id = parts[0]; new ItemTreePath(root, id);")]
	[InlineData("new RaiFile(root, name.Substring(1));")]
	[InlineData("new ImageTreeFile(Regex.Replace(name, pattern, replacement));")]
	[InlineData("var stem = $\"{name}_{template}\"; new ImageFile(stem); new RaiFile(root, stem);")]
	[InlineData("new ItemTreePath(root, name + \"_\" + number);")]
	[InlineData("var id = name[..cut]; new ImageTreeFile(id);")]
	public void ReportsManualNamingOnce(string body) => Assert.Single(Analyze(body));

	[Theory]
	[InlineData("var x = token[..8]; var y = name.Split('_');")]
	[InlineData("new ImageTreeFile(name); new ItemTreePath(root, itemId);")]
	[InlineData("var stem = name.Split('_')[0]; stem = parsed.ItemId; new RaiFile(root, stem);")]
	[InlineData("new ImageTreeFile(root, itemId, template, ext);")]
	[InlineData("var text = $\"{name}_{other}\";")]
	public void LeavesUnrelatedOperationsAlone(string body) => Assert.Empty(Analyze(body));

	[Fact]
	public void RaiMediaUsesConstructorParametersAndResolvedConstants()
	{
		var tree = CSharpSyntaxTree.ParseText("""
			using Target = RaiImage.ImageTreeFile;
			namespace RaiImage {
				public class ImageTreeFile {
					public ImageTreeFile(string root, string itemId) { var prefix = itemId[..8]; }
				}
			}
			class Consumer {
				void Build(string itemId, string raw) {
					const int Prefix = 8;
					var album = itemId[..Prefix];
					var name = raw.Split('_')[0];
					Target target = new(raw.Substring(1), name);
				}
			}
			""");
		var compilation = CSharpCompilation.Create("Fixture", [tree],
			[MetadataReference.CreateFromFile(typeof(object).Assembly.Location)]);
		var findings = RaiKeepArchitectureAnalyzer.AnalyzeSyntaxRoot(tree, null,
			groupFilter: "RaiMedia", semanticModel: compilation.GetSemanticModel(tree));
		Assert.Equal(new[] { 10, 11 }, findings.Where(f => f.RuleId == "RAI024").Select(f => f.Line).Order());
	}

	[Fact]
	public void DirectPitAccessDistinguishesOtherFiles()
	{
		var tree = CSharpSyntaxTree.ParseText("""
			File.ReadAllText("Driver.pit");
			File.WriteAllText($"{name}.pit", text);
			File.ReadAllText("Driver.pit.bak");
			""");
		Assert.Equal(2, RaiKeepArchitectureAnalyzer.AnalyzeSyntaxRoot(tree, "RAI025").Count());
	}
}
