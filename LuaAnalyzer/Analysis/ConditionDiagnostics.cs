using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
using static LuaAnalyzer.Parser.LuaTokenKind;

namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
	private static object Constant(SyntaxToken t)
	{
		return t?.TokenKind switch
		{
			TkString or TkLongString                    => SemanticModel.UnquoteLuaString(t.Text),
			TkInt when long.TryParse(t.Text, out var n) => n,
			TkTrue                                      => true, TkFalse => false, _ => null,
		};
	}

	private static void BindEnumConstants(SyntaxNode tag, EnumSymbol symbol)
	{
		var owner = FindDocOwner(tag.Parent);
		var table = owner?.FirstChild(TableObjectExpr);
		if (table == null)
		{
			return;
		}

		var keys = tag.FirstChild(DocTypeFlag)?.ChildTokens().Any(t => t.Text == "key") == true;
		foreach (var field in table.ChildrenOfKind(TableFieldAssign))
		{
			var key   = KeyToken(field);
			var value = Operands(field).LastOrDefault();
			var item = keys                        ? key?.TokenKind == TkName ? key.Text : Constant(key)
				: value?.SyntaxKind == LiteralExpr ? Constant(value.ChildTokens().FirstOrDefault()) : null;
			if (key != null && key.TokenKind is TkName or TkString or TkLongString)

			{
				symbol.TableMembers[SemanticModel.UnquoteLuaString(key.Text)] = (key.Range, item);
			}

			if (item != null)
			{
				symbol.Constants.Add(item);
				if (key != null)
				{
					symbol.ConstantNames.TryAdd(item, SemanticModel.UnquoteLuaString(key.Text));
				}
			}
			else
			{
				symbol.HasDynamicValues = true;
			}
		}
	}

	private static bool? TruthOf(LuaType type)
	{
		if (type is ModuleType module)
		{
			return TruthOf(module.ExportType);
		}

		if (type is UnionType union)
		{
			var states = union.Types.Select(TruthOf).Distinct().ToArray();
			return states.Length == 1 ? states[0] : null;
		}

		return type switch
		{
			PrimitiveType { Kind: LuaPrimitiveKind.Nil, }                                                                                                                                             => false,
			LiteralType literal                                                                                                                                                                       => literal.Value is not false,
			PrimitiveType { Kind: LuaPrimitiveKind.String or LuaPrimitiveKind.Number or LuaPrimitiveKind.Integer or LuaPrimitiveKind.Table or LuaPrimitiveKind.Function or LuaPrimitiveKind.Thread, } => true,
			ArrayType or ObjectType or FunctionType or NamedType { Name: "file", }                                                                                                                    => true,
			_                                                                                                                                                                                         => null,
		};
	}

	private void CheckConditions()
	{
		foreach (var n in _tree.Root.DescendantsAndSelf().Where(n => n.SyntaxKind is IfStat or ElseIfClauseStat or AssertCallExpr))
		{
			var assertion = n.SyntaxKind == AssertCallExpr;
			var container = assertion ? n.FirstChild(CallArgList) : n;
			if (container == null || Operands(container).FirstOrDefault() is not { } expr)
			{
				continue;
			}

			if (assertion && n.FirstChild(NameExpr) is { } callee && VisibleDeclaration(callee) != null)
			{
				continue;
			}

			var scope = _root.InnermostAt(expr.Start);
			if (!assertion && expr.SyntaxKind == BinaryExpr && (expr.FirstToken(TkEq) != null || expr.FirstToken(TkNe) != null))
			{
				var parts = Operands(expr).ToArray();
				if (parts.Length == 2 && parts.FirstOrDefault(p => p.SyntaxKind == LiteralExpr) is { } literal
					&& Constant(literal.ChildTokens().FirstOrDefault()) is { } constant
					&& InferExpr(parts[0] == literal ? parts[1] : parts[0], scope) is NamedType named)
				{
					var e = _globals?.FindEnum(named.Name) ?? _enums.FirstOrDefault(t => t.Name == named.Name);
					if (e != null && !e.HasDynamicValues && e.Constants.Count > 0 && !e.Constants.Contains(constant))

					{
						ReportIssue(DiagnosticCode.EnumValueMismatch, literal.Range, $"Value {literal.GetText().Trim()} is not in enum '{named.Name}'. Expected: {string.Join(", ", e.Constants)}.");
					}
				}
			}

			var code = assertion ? DiagnosticCode.UnnecessaryAssert : DiagnosticCode.UnnecessaryIf;
			if (!_analyzerConfig.IsDiagnosticEnabled(code))
			{
				continue;
			}

			bool? EvaluateTruth(SyntaxNode part)
			{
				if (part.SyntaxKind == BinaryExpr && (IsAnd(part) || IsOr(part)) && Operands(part).ToArray() is [var l, var r,])

				{
					return IsAnd(part) ? EvaluateTruth(l) & EvaluateTruth(r) : EvaluateTruth(l) | EvaluateTruth(r);
				}

				return TruthOf(InferExpr(part, scope));
			}

			if (assertion && expr.SyntaxKind == IndexExpr && Operands(expr).FirstOrDefault() is { } owner &&
				InferExpr(owner, scope) is TupleType tuple && IndexKey(expr) is long index && (index < 1 || index > tuple.Elements.Count))
			{
				continue;
			}

			if (EvaluateTruth(expr) is not bool truth)
			{
				continue;
			}

			ReportIssue(code, assertion ? n.Range : expr.Range, assertion
				? truth ? "Unnecessary assert: expression is always truthy." : "Impossible assert: expression is always falsy; prefer error()."
				: truth
					? "Condition is always truthy."
					: "Condition is always falsy.");
		}
	}
}
