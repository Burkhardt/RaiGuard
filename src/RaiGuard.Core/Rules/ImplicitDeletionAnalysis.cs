using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Xml;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace RaiGuard.Core.Rules;

internal static class ImplicitDeletionAnalysis
{
	internal static IEnumerable<Location> Find(SyntaxNode root, SemanticModel? model)
	{
		foreach (var call in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
		{
			if (call.Expression is not MemberAccessExpressionSyntax access ||
				call.ArgumentList.Arguments.FirstOrDefault()?.Expression is not { } arg) continue;
			var method = access.Name.Identifier.ValueText;
			if (method is not ("Add" or "AddItems" or "SetProperty" or "Extend" or "ExtendWith" or "Merge")) continue;
			bool add = method is "Add" or "AddItems";
			if (!Receiver(access.Expression, add ? "Pit" : "PitItem", model)) continue;
			if (Bad(arg, model, true) || (add && DetachedDelete(arg, model)))
				yield return call.GetLocation();
		}
		foreach (var assignment in root.DescendantNodes().OfType<AssignmentExpressionSyntax>())
		{
			if (assignment.Left is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "ItemProperty" } property &&
				Receiver(property.Expression, "Pit", model) && Bad(assignment.Right, model, true))
				yield return assignment.GetLocation();
			if (assignment.Left is ElementAccessExpressionSyntax index && Receiver(index.Expression, "PitItem", model)
				&& Bad(assignment.Right, model, false))
				yield return assignment.GetLocation();
		}
	}

	private static bool Receiver(ExpressionSyntax expr, string kind, SemanticModel? model)
	{
		var type = model?.GetTypeInfo(expr).Type;
		if (type != null && type.TypeKind != TypeKind.Error)
			return type.Name == kind && type.ContainingNamespace?.ToDisplayString() == "JsonPit";
		if (expr is ElementAccessExpressionSyntax index)
			return kind == "PitItem" && Receiver(index.Expression, "Pit", model);
		if (expr is not IdentifierNameSyntax id) return false;
		var method = expr.Ancestors().OfType<BaseMethodDeclarationSyntax>().FirstOrDefault();
		return method != null && (method.ParameterList.Parameters.Any(p =>
			p.Identifier.ValueText == id.Identifier.ValueText && p.Type?.GetLastToken().ValueText == kind)
			|| method.DescendantNodes().OfType<VariableDeclaratorSyntax>().Any(v =>
				v.SpanStart < expr.SpanStart && v.Identifier.ValueText == id.Identifier.ValueText &&
				v.Initializer?.Value is ObjectCreationExpressionSyntax c && c.Type.GetLastToken().ValueText == kind));
	}

	private static bool DetachedDelete(ExpressionSyntax arg, SemanticModel? model)
	{
		if (arg is not IdentifierNameSyntax ||
			model?.GetSymbolInfo(arg).Symbol is not ILocalSymbol local ||
			local.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is not VariableDeclaratorSyntax
				{ Initializer.Value: ObjectCreationExpressionSyntax creation } declaration ||
			creation.Type.GetLastToken().ValueText != "PitItem" ||
			declaration.Ancestors().OfType<BlockSyntax>().FirstOrDefault() is not { } block) return false;
		bool deleted = Bad(creation, model, true);
		foreach (var statement in block.Statements.Where(s => s.SpanStart > declaration.Span.End && s.Span.End <= arg.SpanStart))
		{
			if (statement is not ExpressionStatementSyntax es) return false;
			if (es.Expression is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax m }
				&& SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(m.Expression).Symbol, local))
				deleted = m.Name.Identifier.ValueText is "Delete" or "DeleteProperty" or "DeletePropertyPath";
			else if (es.Expression is AssignmentExpressionSyntax a && a.Left is ElementAccessExpressionSyntax index &&
				SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(index.Expression).Symbol, local))
				deleted = Bad(a.Right, model, false);
			else if (es.Expression is AssignmentExpressionSyntax set && set.Left is MemberAccessExpressionSyntax field &&
				SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(field.Expression).Symbol, local))
				deleted = field.Name.Identifier.ValueText == "Deleted" && set.Right.IsKind(SyntaxKind.TrueLiteralExpression);
			else return false;
		}
		return deleted;
	}

	private static bool Bad(ExpressionSyntax value, SemanticModel? model, bool payload)
	{
		switch (value)
		{
			case CastExpressionSyntax cast: return Bad(cast.Expression, model, payload);
			case ParenthesizedExpressionSyntax p: return Bad(p.Expression, model, payload);
			case PostfixUnaryExpressionSyntax p when p.IsKind(SyntaxKind.SuppressNullableWarningExpression):
				return Bad(p.Operand, model, payload);
			case AnonymousObjectCreationExpressionSyntax obj:
				return obj.Initializers.Any(i => Bad(i.Expression, model, false));
			case ObjectCreationExpressionSyntax c:
				var name = c.Type.GetLastToken().ValueText;
				if (name is "JArray" or "List" || c.Type is ArrayTypeSyntax) return false;
				if (name == "PitItem" && c.ArgumentList?.Arguments.Count >= 2 &&
					Bad(c.ArgumentList.Arguments[1].Expression, model, true)) return true;
				return c.Initializer?.Expressions.OfType<AssignmentExpressionSyntax>().Any(a =>
					Bad(a.Right, model, false) || name == "PitItem" && a.Left.ToString() == "Deleted" &&
					a.Right.IsKind(SyntaxKind.TrueLiteralExpression)) == true;
			case LiteralExpressionSyntax lit when lit.IsKind(SyntaxKind.NullLiteralExpression): return true;
			case InvocationExpressionSyntax call when call.Expression.ToString() == "JValue.CreateNull": return true;
		}
		if (!payload) return false;
		var text = (value as LiteralExpressionSyntax)?.Token.ValueText ?? model?.GetConstantValue(value).Value as string;
		if (text == null || !text.Contains("null")) return false;
		try
		{
			using var reader = JsonReaderWriterFactory.CreateJsonReader(Encoding.UTF8.GetBytes(text), XmlDictionaryReaderQuotas.Max);
			while (reader.Read())
			{
				if (reader.NodeType != XmlNodeType.Element) continue;
				if (reader.GetAttribute("type") == "null") return true;
				if (reader.GetAttribute("type") == "array" && reader.Depth != 0 && !reader.IsEmptyElement)
				{
					var depth = reader.Depth;
					while (reader.Read() && reader.Depth > depth) { }
				}
			}
		}
		catch (XmlException) { }
		return false;
	}
}
