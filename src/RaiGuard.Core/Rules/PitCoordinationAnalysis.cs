using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace RaiGuard.Core.Rules;

/// <summary>Inspect the engine itself as well as consumers, including rail's syntax-only mode.</summary>
internal static class PitCoordinationAnalysis
{
	internal static IEnumerable<Location> Find(SyntaxNode root)
	{
		foreach (var node in root.DescendantNodes())
		{
			if (node is ObjectCreationExpressionSyntax creation && creation.ArgumentList is { } args)
			{
				var type = creation.Type.GetLastToken().ValueText;
				if (type is "Mutex" or "Semaphore" &&
					(args.Arguments.Any(a => Target(a.Expression)) || InClaim(creation)))
					yield return creation.GetLocation();
				if (type == "FileStream" && UnsafeOpen(args))
					yield return creation.GetLocation();
			}
			if (node is not InvocationExpressionSyntax call ||
				call.Expression is not MemberAccessExpressionSyntax member) continue;
			var name = member.Name.Identifier.ValueText;
			var arguments = call.ArgumentList.Arguments;
			// string.Replace edits text, not a file.
			if (name == "Replace" && member.Expression.GetLastToken().ValueText != "File" &&
				arguments.Count < 3) continue;
			if (name is "Move" or "MoveTo" or "Replace" or "Rename" or "mv")
			{
				if (Target(member.Expression) || arguments.Take(2).Any(a => Target(a.Expression)))
					yield return call.GetLocation();
			}
			else if (name == "Open" && UnsafeOpen(call.ArgumentList))
				yield return call.GetLocation();
			else if (name is "Lock" or "TryLock" or "AcquireLock" or "WriteNewDurable" or "CreateNew")
			{
				if (InClaim(call) || Target(member.Expression) || arguments.Any(a => Target(a.Expression)))
					yield return call.GetLocation();
			}
		}
	}

	private static bool InClaim(SyntaxNode node) =>
		node.FirstAncestorOrSelf<MethodDeclarationSyntax>()?.Identifier.ValueText is
			"TryAcquireMaster" or "ClaimAvailableTicket" or "ClaimLocalTicket" or "ReturnClaim";

	private static bool UnsafeOpen(ArgumentListSyntax args) =>
		args.Arguments.FirstOrDefault()?.Expression is { } file &&
		(Target(file) || InClaim(args)) && args.Arguments.Any(a =>
			a.Expression is MemberAccessExpressionSyntax mode &&
			mode.ToString() is "FileShare.None" or "System.IO.FileShare.None" or
				"FileMode.CreateNew" or "System.IO.FileMode.CreateNew");

	private static bool Target(ExpressionSyntax expression, int depth = 0)
	{
		if (depth > 6) return false;
		foreach (var token in expression.DescendantTokens())
		{
			var text = token.ValueText.ToLowerInvariant();
			if (text.EndsWith(".pit", StringComparison.Ordinal) || text.EndsWith("master.flag", StringComparison.Ordinal) ||
				text.EndsWith(".cava-claim", StringComparison.Ordinal) || text.EndsWith(".pit.lock", StringComparison.Ordinal) ||
				text.EndsWith(".flag.lock", StringComparison.Ordinal) || text.StartsWith("jsonpitclaim-", StringComparison.Ordinal) ||
				text is "masterflag" or "masterflagfile" or "pitfile" or "pitpath" or "canonicalfile") return true;
		}
		if (expression is IdentifierNameSyntax id)
		{
			foreach (var block in id.Ancestors().OfType<BlockSyntax>())
			{
				var local = block.Statements.OfType<LocalDeclarationStatementSyntax>()
					.Where(s => s.SpanStart < id.SpanStart).SelectMany(s => s.Declaration.Variables)
					.FirstOrDefault(v => v.Identifier.ValueText == id.Identifier.ValueText);
				if (local != null) return local.Initializer != null && Target(local.Initializer.Value, depth + 1);
			}
		}
		return false;
	}
}
