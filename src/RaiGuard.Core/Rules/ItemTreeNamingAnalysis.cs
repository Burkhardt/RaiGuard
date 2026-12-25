using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace RaiGuard.Core.Rules;

internal static class ItemTreeNamingAnalysis
{
	private const string Parse = "Use ImageTreeFile to parse ItemId, ImageNumber, NameExt and Ext.";
	private const string Compose = "Use the structured ImageTreeFile constructor or a rendering target to compose the name.";
	private const string Geometry = "Use ItemTreePath.Topdir and Subdir for the configured convention.";

	internal static void Analyze(SyntaxNode root, SemanticModel? model, Action<Location, string> report)
	{
		var seen = new HashSet<int>();
		void Warn(SyntaxNode node, string message)
		{
			if (seen.Add(node.SpanStart))
				report(node.GetLocation(), message);
		}

		// These are the convention owners. Keep consumer code in the same file in scope.
		foreach (var node in root.DescendantNodes(descendIntoChildren: n =>
			!(n is ClassDeclarationSyntax owner &&
			owner.Identifier.ValueText is "ImageFile" or "ImageTreeFile" or "ItemTreePath" &&
			owner.Parent is BaseNamespaceDeclarationSyntax ns && ns.Name.ToString() == "RaiImage")))
		{
			if (node is BaseObjectCreationExpressionSyntax creation && creation.ArgumentList is { } args)
			{
				var resolved = model?.GetTypeInfo(creation).Type;
				var type = resolved is { TypeKind: not TypeKind.Error } ? resolved.Name :
					(creation as ObjectCreationExpressionSyntax)?.Type.GetLastToken().ValueText;
				if (type is not ("ItemTreePath" or "ImageTreeFile" or "ImageFile" or "RaiFile"))
					continue;
				foreach (var arg in args.Arguments)
				{
					var parameter = arg.NameColon?.Name.Identifier.ValueText ??
						(model?.GetOperation(arg) as IArgumentOperation)?.Parameter?.Name;
					if (parameter != null && parameter.ToLowerInvariant() is not ("file" or "filename" or "name" or "itemname" or "itemid"))
						continue;
					Inspect(arg.Expression, new HashSet<SyntaxNode>(), model, Warn);
				}
			}
			else if (node is ElementAccessExpressionSyntax access && IsId(access.Expression, model) &&
				access.ArgumentList.Arguments.FirstOrDefault()?.Expression is RangeExpressionSyntax range &&
				(Width(range.LeftOperand, model) || Width(range.RightOperand, model)))
				Warn(access, Geometry);
			else if (node is InvocationExpressionSyntax call && call.Expression is MemberAccessExpressionSyntax member)
			{
				var name = member.Name.Identifier.ValueText;
				if (name == "Substring" && IsId(member.Expression, model) && call.ArgumentList.Arguments.Any(a => Width(a.Expression, model)))
					Warn(call, Geometry);
				else if (Delimiter(call) && (IsId(member.Expression, model) || SplitsStemAndExtension(call, member)))
					Warn(call, Parse);
				else if (name is "Match" or "IsMatch" && call.ArgumentList.Arguments.Any(a => IsId(a.Expression, model)) &&
					(member.Expression is InvocationExpressionSyntax factory && IsId(factory.Expression, model) || IsRegex(call, model)))
					Warn(call, Parse);
			}
			else if (node is InterpolatedStringExpressionSyntax text && Composed(text) &&
				(text.Contents.OfType<InterpolationSyntax>().Any(i => IsId(i.Expression, model)) ||
				text.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault()?.Identifier.ValueText == "ItemId"))
				Warn(text, Compose);
		}
	}

	private static bool IsId(ExpressionSyntax expr, SemanticModel? model, int depth = 0)
	{
		if (model?.GetTypeInfo(expr).Type is { TypeKind: not TypeKind.Error, SpecialType: not SpecialType.System_String })
			return false;
		if (expr.GetLastToken().ValueText.ToLowerInvariant() is "itemid" or "item_id" or "sourceitemid" or "targetitemid")
			return true;
		return depth < 8 && expr is IdentifierNameSyntax &&
			model?.GetSymbolInfo(expr).Symbol is ILocalSymbol local &&
			local.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is VariableDeclaratorSyntax { Initializer.Value: { } value } &&
			value.SyntaxTree == expr.SyntaxTree && IsId(value, model, depth + 1);
	}

	private static bool Width(ExpressionSyntax? expr, SemanticModel? model) =>
		expr != null && (expr.ToString() is "8" or "10" || model == null && expr.ToString() == "Album8Length" ||
			model?.GetConstantValue(expr).Value is 8 or 10);

	private static bool Composed(InterpolatedStringExpressionSyntax text) =>
		text.Contents.OfType<InterpolatedStringTextSyntax>().Any(t => t.TextToken.ValueText == "_");

	private static bool Delimiter(InvocationExpressionSyntax call) =>
		call.Expression is MemberAccessExpressionSyntax member &&
		member.Name.Identifier.ValueText is "Split" or "IndexOf" or "LastIndexOf" &&
		call.ArgumentList.Arguments.FirstOrDefault()?.Expression is LiteralExpressionSyntax delimiter &&
		delimiter.Token.ValueText is "_" or ".";

	private static bool SplitsStemAndExtension(InvocationExpressionSyntax call, MemberAccessExpressionSyntax member)
	{
		if (member.Expression is not IdentifierNameSyntax { Identifier.ValueText: "stem" } ||
			call.ArgumentList.Arguments[0].Expression is not LiteralExpressionSyntax { Token.ValueText: "_" })
			return false;
		return call.Ancestors().OfType<BlockSyntax>().FirstOrDefault()?.DescendantNodes()
			.OfType<InvocationExpressionSyntax>().Any(other => other.SpanStart < call.SpanStart && Delimiter(other) &&
				other.ArgumentList.Arguments[0].Expression is LiteralExpressionSyntax { Token.ValueText: "." }) == true;
	}

	private static bool IsRegex(InvocationExpressionSyntax call, SemanticModel? model) =>
		call.Expression is MemberAccessExpressionSyntax member &&
		member.Name.Identifier.ValueText is "Match" or "IsMatch" or "Split" or "Replace" &&
		(model?.GetTypeInfo(member.Expression).Type?.ToDisplayString() == "System.Text.RegularExpressions.Regex" ||
		member.Expression.GetLastToken().ValueText == "Regex" || member.Expression is ObjectCreationExpressionSyntax { Type: IdentifierNameSyntax { Identifier.ValueText: "Regex" } });

	// Follow simple preceding local definitions within the same block, including rail's syntax-only mode.
	private static void Inspect(ExpressionSyntax expr, HashSet<SyntaxNode> visited, SemanticModel? model, Action<SyntaxNode, string> warn)
	{
		if (!visited.Add(expr) || visited.Count > 64)
			return;
		if (expr is InterpolatedStringExpressionSyntax text && Composed(text) ||
			expr is BinaryExpressionSyntax binary && binary.IsKind(SyntaxKind.AddExpression) &&
			binary.DescendantNodes().OfType<LiteralExpressionSyntax>().Any(l => l.Token.ValueText == "_"))
		{
			warn(expr, Compose);
			return;
		}
		if (expr is ElementAccessExpressionSyntax index && index.ArgumentList.Arguments.Any(a => a.Expression is RangeExpressionSyntax) ||
			expr is InvocationExpressionSyntax call && (Delimiter(call) || IsRegex(call, model) ||
			call.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Substring" }))
		{
			warn(expr, Parse);
			return;
		}
		if (expr is IdentifierNameSyntax id)
		{
			foreach (var block in id.Ancestors().OfType<BlockSyntax>())
			foreach (var statement in block.Statements.Where(s => s.Span.End <= id.SpanStart).Reverse())
			{
				var value = statement switch
				{
					LocalDeclarationStatementSyntax local => local.Declaration.Variables.FirstOrDefault(v =>
						v.Identifier.ValueText == id.Identifier.ValueText)?.Initializer?.Value,
					ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax assignment }
						when assignment.Left.ToString() == id.Identifier.ValueText => assignment.Right,
					_ => null
				};
				if (value == null)
					continue;
				Inspect(value, visited, model, warn);
				return;
			}
		}
		foreach (var child in expr.ChildNodes().OfType<ExpressionSyntax>())
			Inspect(child, visited, model, warn);
	}
}
