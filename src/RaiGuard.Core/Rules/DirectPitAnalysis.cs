using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace RaiGuard.Core.Rules;

internal static class DirectPitAnalysis
{
	internal static IEnumerable<Location> Find(SyntaxNode root, SemanticModel? model)
	{
		foreach (var node in root.DescendantNodes())
		{
			if (node is InvocationExpressionSyntax call)
			{
				var method = call.Expression.GetLastToken().ValueText;
				if (method.EndsWith("Async", StringComparison.Ordinal)) method = method.Substring(0, method.Length - 5);
				if (method is not ("ReadAllText" or "ReadAllBytes" or "ReadAllLines" or "ReadLines" or
					"WriteAllText" or "WriteAllBytes" or "WriteAllLines" or "AppendAllText" or "AppendAllLines" or
					"AppendText" or "Open" or "OpenText" or "OpenRead" or "OpenWrite" or "Create" or "CreateText" or
					"Delete" or "Copy" or "Move" or "Replace" or "Exists" or "OpenHandle")) continue;
				if (model?.GetSymbolInfo(call).Symbol is IMethodSymbol resolved &&
					resolved.ContainingType.SpecialType == SpecialType.System_String) continue;
				if (method is "Replace" or "Copy" or "Delete" or "Exists" or "Move" &&
					call.Expression is MemberAccessExpressionSyntax member && member.Expression.GetLastToken().ValueText != "File" &&
					model?.GetSymbolInfo(member.Expression).Symbol?.Name != "File") continue;
				var paths = method is "Copy" or "Move" or "Replace" ? 2 : 1;
				if (call.ArgumentList.Arguments.Where((a, i) => a.NameColon == null ? i < paths :
					a.NameColon.Name.Identifier.ValueText is "path" or "sourceFileName" or "destFileName" or "destinationFileName")
					.Any(a => IsPit(a.Expression, model)))
					yield return call.GetLocation();
			}
			else if (node is ObjectCreationExpressionSyntax creation &&
				creation.Type.GetLastToken().ValueText is "FileStream" or "StreamReader" or "StreamWriter" or "FileInfo" &&
				creation.ArgumentList?.Arguments.FirstOrDefault()?.Expression is { } path && IsPit(path, model))
				yield return creation.GetLocation();
		}
	}

	private static bool IsPit(ExpressionSyntax path, SemanticModel? model)
	{
		int budget = 128;
		// Unknown components separate known fragments, so a dynamic prefix is fine
		// but a dynamic extension can never complete a suffix by accident.
		string Fold(ExpressionSyntax expression)
		{
			if (--budget < 0) return "\0";
			if (model?.GetConstantValue(expression).Value is string text) return text;
			switch (expression)
			{
				case LiteralExpressionSyntax literal: return literal.Token.ValueText;
				case ParenthesizedExpressionSyntax parens: return Fold(parens.Expression);
				case BinaryExpressionSyntax add when add.IsKind(SyntaxKind.AddExpression):
					return Fold(add.Left) + Fold(add.Right);
				case InterpolatedStringExpressionSyntax template:
					return string.Concat(template.Contents.Select(part => part switch
					{
						InterpolatedStringTextSyntax chunk => chunk.TextToken.ValueText,
						InterpolationSyntax { FormatClause: null, AlignmentClause: null } slot => Fold(slot.Expression),
						_ => "\0"
					}));
				case InvocationExpressionSyntax join when join.Expression.GetLastToken().ValueText is "Combine" or "Join" &&
					join.ArgumentList.Arguments.LastOrDefault() is { } leaf:
					return "\0" + Fold(leaf.Expression);
				case IdentifierNameSyntax id:
					if (model?.GetSymbolInfo(id).Symbol is ILocalSymbol local &&
						local.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is VariableDeclaratorSyntax { Initializer.Value: { } value } &&
						value.SyntaxTree == id.SyntaxTree && value.Span.End < id.SpanStart)
					{
						var writes = value.Ancestors().OfType<BlockSyntax>().FirstOrDefault()?.DescendantNodes()
							.OfType<AssignmentExpressionSyntax>().Where(a => a.SpanStart > value.Span.End &&
								a.Span.End < id.SpanStart && a.Left.ToString() == id.Identifier.ValueText);
						if (writes?.Any() == true) return "\0";
						return Fold(value);
					}
					break;
			}
			return "\0";
		}
		return Fold(path).EndsWith(".pit", StringComparison.OrdinalIgnoreCase);
	}
}
