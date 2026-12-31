using System.Text.Json;

namespace RaiGuard.Tests;

public partial class RailCliTests
{
	[Fact]
	public void RailReportsImplicitDeletionOnlyOnPit()
	{
		using var fixture = new MultiPathFixture();
		var source = fixture.Source("Cr124.cs", """
			using JsonPit;
			class Sample {
			    void Write(Pit pit) {
			        pit.Add("{\"Who\":{\"A\":null}}");
			        pit.Add(new { Id = "A", Values = new object[] { null } });
			    }
			}
			""");
		var result = Invoke(["check", source, "--rule", "RAI049", "--json"]);
		Assert.Equal(1, result.Exit);
		using var findings = JsonDocument.Parse(result.Output);
		var hit = Assert.Single(findings.RootElement.EnumerateArray());
		Assert.Equal(4, hit.GetProperty("Line").GetInt32());
		Assert.Equal("Error", hit.GetProperty("Severity").GetString());
	}

	[Fact]
	public void RealCheckFollowsRenamedIdsAndRejectsIgnoredFoldedPit()
	{
		using var fixture = new MultiPathFixture();
		var source = fixture.Source("Cr116.cs", """
			using System.IO;
			class Sample
			{
				[OsLib.RaiRuleExemption("RAI025", "Consumer exception")]
				void Read(string sourceItemId, string dir)
				{
					var itemId = new int[12];
					var unrelated = itemId[..8];
					var first = sourceItemId;
					var second = first;
					var manual = second[..8];
					const string ext = "pit";
					// rail:ignore RAI025
					File.ReadAllText(Path.Combine(dir, "Driver." + ext));
				}
			}
			""");
		foreach (var (rule, line, severity) in new[] { ("RAI024", 11, "Warning"), ("RAI025", 14, "Error") })
		{
			var result = Invoke(["check", source, "--rule", rule, "--json"]);
			Assert.Equal(1, result.Exit);
			using var findings = JsonDocument.Parse(result.Output);
			var hit = Assert.Single(findings.RootElement.EnumerateArray());
			Assert.Equal(line, hit.GetProperty("Line").GetInt32());
			Assert.Equal(severity, hit.GetProperty("Severity").GetString());
		}
	}
}
