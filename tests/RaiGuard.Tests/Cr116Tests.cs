using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using RaiGuard.Core.Rules;

namespace RaiGuard.Tests;

public class Cr116Tests
{
	private static List<SyntaxDiagnosticFinding> Analyze(string rule, string body)
	{
		var tree = CSharpSyntaxTree.ParseText("using System.IO; class Example { void Run(string sourceItemId, string dir) {\n" + body + "\n}}");
		var compilation = CSharpCompilation.Create("Sample", [tree], [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)]);
		return RaiKeepArchitectureAnalyzer.AnalyzeSyntaxRoot(tree, rule, semanticModel: compilation.GetSemanticModel(tree));
	}

	[Theory]
	[InlineData("var itemId = new int[20]; var v = itemId[..8];", 0)]
	[InlineData("var itemId = new System.Collections.Generic.List<string>(); var v = itemId[..8];", 0)]
	[InlineData("var first = sourceItemId; var second = first; var v = second[..8];", 1)]
	[InlineData("string myId = sourceItemId; var v = myId.Substring(0,10);", 1)]
	[InlineData("var another = dir; var v = another[..8];", 0)]
	public void ChecksTypesAndRenamedLocals(string code, int count) =>
		Assert.Equal(count, Analyze("RAI024", code).Count);

	[Fact]
	public void ExplicitDeletionRequiredForJsonPitOnly()
	{
		var hits = Analyze("RAI049", """
			var pit = new Pit();
			pit.Add(new PitItem("id", new { What = new { Target = (string)null } }));
			pit["id"].SetProperty(new { F = (object)null });
			const string json = "{\"F\":null}";
			pit.Add(json);
			var change = new PitItem("A");
			change.DeleteProperty("F");
			pit.Add(change);
			pit["id"].SetProperty(new { Values = new object[] { null, new { A = (string)null } } });
			pit["id"].DeleteProperty("F");
			pit.Add("{\"Data\":[null,{\"x\":null}]}");
			other.Add(new { F = (object)null });
			""");
		Assert.Equal(4, hits.Count);
		Assert.All(hits, h => Assert.Equal(DiagnosticSeverity.Error, h.Descriptor.DefaultSeverity));
	}

	[Fact]
	public void MandatoryPitErrorsSurviveBothIgnoreFormsAndPragmas()
	{
		var hits = Analyze("RAI025", """
			// rail:ignore-file RAI025
			#pragma warning disable RAI025
			const string ext = "pit";
			const string NAME = "Driver." + ext;
			File.ReadAllText("Driver." + ext); // rail:ignore RAI025
			File.ReadAllText(dir + "/" + NAME);
			var full = Path.Combine(dir, NAME);
			File.ReadAllText(full);
			File.OpenRead($"{dir}/Driver.{ext}");
			new StreamReader(dir + "/Driver.PIT");
			File.WriteAllText("data.txt", "x.pit");
			File.WriteAllText(contents: "x.pit", path: "ok");
			File.ReadAllText(NAME.Replace(".pit", ".json"));
			File.OpenRead(NAME + ".bak");
			File.OpenRead("Driver." + dir);
			""");
		Assert.Equal(5, hits.Count);
		Assert.All(hits, hit => {
			Assert.Equal(DiagnosticSeverity.Error, hit.Descriptor.DefaultSeverity);
			Assert.Contains(WellKnownDiagnosticTags.NotConfigurable, hit.Descriptor.CustomTags);
		});
	}
}
