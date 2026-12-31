using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;

namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
	private bool TryRawAccess(SyntaxNode call, Scope scope, out Symbol owner, out LuaType result)
	{
		owner  = null;
		result = LuaType.Unknown;
		if (call.FirstChild(NameExpr) is not { } callee || VisibleDeclaration(callee) != null ||
			call.FirstChild(CallArgList) is not { } list)
		{
			return false;
		}

		var args  = Operands(list).ToArray();
		var write = callee.NameText() == "rawset";
		if (args.Length != (write ? 3 : 2))
		{
			return false;
		}

		if (!write && callee.NameText() == "rawget" && KnownKey(args[1]) is { } readKey &&
			UnwrapModule(InferExpr(args[0], scope)) is UnionType union && union.Types.All(t => t is ObjectType))
		{
			var keys = readKey is KeyChoices choices ? choices.Keys.ToArray() : [readKey,];
			result = LuaType.UnionOf(union.Types.Cast<ObjectType>().SelectMany(table => keys.Select(k =>
				k is string text && table.OwnKeys != null && !table.OwnKeys.Contains(text) ? LuaType.Nil : table.Fields.FirstOrDefault(f => Equals(FieldKey(f), k))?.ValueType ?? LuaType.Nil)).ToArray());
			return true;
		}

		if (!write && args[1].SyntaxKind == NameExpr && _keyReads.GetValueOrDefault(args[1].Start) is KeyChoices &&
			UnwrapModule(InferExpr(args[0], scope)) is ObjectType objWithChoices && ChoiceRead(args[1], objWithChoices, true) is { } choice)
		{
			result = choice;
			return true;
		}

		if (LiteralKey(args[1]) is not { } key)
		{
			return false;
		}

		var source = args[0];
		if (source.SyntaxKind == NameExpr)
		{
			owner = VisibleDeclaration(source);
		}

		var type = UnwrapModule(InferExpr(source, scope));
		if (owner != null && !_flowReads.ContainsKey(source.Start) && type is not ObjectType)

		{
			type = LocalExport(source, call.Start) ?? type;
		}

		if (type is not ObjectType && !type.Equals(LuaType.Table))
		{
			return false;
		}

		if (!write && type is not ObjectType)
		{
			return true;
		}

		var obj = type as ObjectType ?? new ObjectType([]);
		if (!write)
		{
			result = key is string name && obj.OwnKeys != null && !obj.OwnKeys.Contains(name) ? LuaType.Nil : obj.Fields.FirstOrDefault(f => Equals(FieldKey(f), key))?.ValueType ?? LuaType.Nil;
			return true;
		}

		result = WriteField(obj, key, InferExpr(args[2], scope));
		return true;
	}

	private sealed class KeyChoices(HashSet<object> keys)
	{
		public readonly HashSet<object> Keys = keys;

		public override bool Equals(object obj)
		{
			return obj is KeyChoices other && Keys.SetEquals(other.Keys);
		}

		public override int GetHashCode()
		{
			return Keys.Count;
		}
	}

	private object KnownKey(SyntaxNode expr)
	{
		return expr?.SyntaxKind == NameExpr ? _keyReads.GetValueOrDefault(expr.Start) : LiteralKey(expr);
	}

	private bool ProxyChoiceWrite(SyntaxNode receiver, SyntaxNode index, SyntaxNode value, State state, State input, Func<LuaType, LuaType> compound)
	{
		if (KnownKey(index) is not KeyChoices choices || TableIdentity(receiver, input) is not int id ||
			(!state.Links.ContainsKey((id, "__newindex")) && !state.Methods.ContainsKey((id, MetaHook.Write))))
		{
			return false;
		}

		var source = Shape(input, id);
		if (input.Links.ContainsKey((id, "__index")))
		{
			source = LivePrototype(input, id, source);
		}

		var branches = new List<State>();
		foreach (var key in choices.Keys)
		{
			var branch = new State(state);
			branches.Add(branch);
			if (WriteDestination(branch, id, key) is not int target)
			{
				continue;
			}

			var shape = Shape(branch, target);
			if (shape is not ObjectType && !shape.Equals(LuaType.Table))
			{
				continue;
			}

			var obj      = shape as ObjectType ?? new ObjectType([]);
			var prior    = (source as ObjectType)?.Fields.FirstOrDefault(f => Equals(FieldKey(f), key));
			var previous = prior?.ValueType;
			if (compound != null && source is ObjectType proxy && input.Methods.TryGetValue((id, MetaHook.Read), out var getter))

			{
				previous = GetterResult(getter, input, id, proxy, key, receiver.Start) ?? previous;
			}

			var computed = compound?.Invoke(previous ?? LuaType.Nil);
			var own      = key is string name && obj.OwnKeys != null ? obj.OwnKeys.Contains(name) : obj.Fields.Any(f => Equals(FieldKey(f), key));
			if (!own && branch.Methods.TryGetValue((target, MetaHook.Write), out var setter))
			{
				InvokeSetter(setter, target, key, value, branch, input, computed);
				continue;
			}

			if (!own && obj.NewIndex != null)
			{
				continue;
			}

			if (computed != null)
			{
				branch.Children.Remove((target, key));
				branch.Methods.Remove((target, key));
			}

			var next = computed ?? TableValue(value, branch, input, target, key);
			SetShape(branch, target, WriteField(obj, key, next));
			RefreshMeta(branch, target, key);
		}

		var merged = JoinPaths(branches);
		if (merged == null)
		{
			return false;
		}

		foreach (var pair in merged)
		{
			state[pair.Key] = pair.Value;
		}

		state.Children.Clear();
		foreach (var pair in merged.Children)
		{
			state.Children.Add(pair.Key, pair.Value);
		}

		state.Methods.Clear();
		foreach (var pair in merged.Methods)
		{
			state.Methods.Add(pair.Key, pair.Value);
		}

		state.Links.Clear();
		foreach (var pair in merged.Links)
		{
			state.Links.Add(pair.Key, pair.Value);
		}

		return true;
	}

	private bool ChoiceWrite(SyntaxNode receiver, SyntaxNode index, SyntaxNode value, State state, State input, Func<LuaType, LuaType> compoundResult = null)
	{
		if (KnownKey(index) is not KeyChoices choices || TableIdentity(receiver, input) is not int id ||
			PlainSequence(Shape(state, id)) is not { } original)
		{
			return false;
		}

		// Each possible slot retains its old value on every other branch.
		var fields = original.Fields.Where(f => !choices.Keys.Contains(FieldKey(f))).ToList();
		foreach (var key in choices.Keys)
		{
			var     old    = original.Fields.FirstOrDefault(f => Equals(FieldKey(f), key));
			var     branch = new State(state);
			var     slot   = (id, key);
			LuaType next;
			if (compoundResult == null)
			{
				next = TableValue(value, branch, input, id, key);
			}
			else
			{
				var prior = (Shape(input, id) as ObjectType)?.Fields.FirstOrDefault(f => Equals(FieldKey(f), key));
				next = compoundResult(prior?.ValueType ?? LuaType.Nil);
				branch.Children.Remove(slot);
				branch.Methods.Remove(slot);
			}

			if (!branch.Children.TryGetValue(slot, out var child) || state.Children.GetValueOrDefault(slot) != child)
			{
				state.Children.Remove(slot);
			}

			if (state.Methods.GetValueOrDefault(slot)?.Id != branch.Methods.GetValueOrDefault(slot)?.Id)
			{
				state.Methods.Remove(slot);
			}

			if (old == null && next.Equals(LuaType.Nil))
			{
				continue;
			}

			fields.Add(ExactField(key, LuaType.UnionOf(old?.ValueType ?? LuaType.Nil, next), old == null || old.Optional || next.Equals(LuaType.Nil)));
		}

		SetShape(state, id, new ObjectType(fields));
		return true;
	}

	private LuaType ChoiceRead(SyntaxNode site, ObjectType table, bool raw)
	{
		if (site?.SyntaxKind != NameExpr || _keyReads.GetValueOrDefault(site.Start) is not KeyChoices choices ||
			(table.Metatable == null && table.Fields.Any(f => FieldKey(f) == null)))
		{
			return null;
		}

		var types = new List<LuaType>();
		foreach (var field in table.Fields)
		{
			var key = FieldKey(field);
			if (raw && key is string name && table.OwnKeys != null && !table.OwnKeys.Contains(name))
			{
				continue;
			}

			if (key != null && choices.Keys.Contains(key))
			{
				types.Add(field.ValueType);
			}
		}

		if (types.Count != choices.Keys.Count)
		{
			if (!raw)
			{
				return LuaType.Unknown;
			}

			types.Add(LuaType.Nil);
		}

		return LuaType.UnionOf(types.ToArray());
	}

	private Dictionary<int, object> _keyReads = [];

	internal object HoverConstant(SyntaxNode expr)
	{
		if (expr == null)
		{
			return null;
		}

		if (LiteralKey(expr) is { } value)
		{
			return value;
		}

		var negative = expr.SyntaxKind == UnaryExpr && expr.FirstToken(LuaTokenKind.TkMinus) != null;
		var literalNode = negative ? expr.FirstChild(LiteralExpr) : expr;
		if (literalNode?.SyntaxKind == LiteralExpr && literalNode.FirstToken(LuaTokenKind.TkFloat) is { } token &&
			double.TryParse(token.Text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number))
		{
			return negative ? -number : number;
		}

		return expr.SyntaxKind == NameExpr && InferExpr(expr, _root.InnermostAt(expr.Start)) is LiteralType literal ? literal.Value : null;
	}

	private object LiteralKey(SyntaxNode expr)
	{
		if (expr?.SyntaxKind == NameExpr)
		{
			return _keyReads.GetValueOrDefault(expr.Start) is KeyChoices ? null : _keyReads.GetValueOrDefault(expr.Start);
		}

		if (expr?.SyntaxKind is BinaryExpr or ParenExpr or UnaryExpr)
		{
			var todo   = new Stack<(SyntaxNode Node, bool Exit)>();
			var values = new Stack<object>();
			todo.Push((expr, false));
			while (todo.TryPop(out var frame))
			{
				var node = frame.Node;
				if (node.SyntaxKind is not (BinaryExpr or UnaryExpr or ParenExpr))
				{
					var leaf = LiteralKey(node);
					if (leaf == null)
					{
						return null;
					}

					values.Push(leaf);
					continue;
				}

				if (!frame.Exit)
				{
					var children = Operands(node).ToArray();
					if (children.Length != (node.SyntaxKind == BinaryExpr ? 2 : 1))
					{
						return null;
					}

					todo.Push((node, true));
					for (var i = children.Length - 1; i >= 0; i--)
					{
						todo.Push((children[i], false));
					}

					continue;
				}

				if (node.SyntaxKind == ParenExpr)
				{
					continue;
				}

				var right = values.Pop();
				if (node.SyntaxKind == UnaryExpr)
				{
					if (node.FirstToken(LuaTokenKind.TkMinus) == null || right is not long number || number == long.MinValue)
					{
						return null;
					}

					values.Push(-number);
					continue;
				}

				var value = Combine(node, values.Pop(), right);
				if (value == null)
				{
					return null;
				}

				values.Push(value);
			}

			return values.Pop();
		}

		static object Combine(SyntaxNode expr, object left, object right)
		{
			if (left is string s && right is string t && expr.FirstToken(LuaTokenKind.TkConcat) != null && s.Length + t.Length <= 65536)
			{
				return s + t;
			}

			if (left is not long a || right is not long b)
			{
				return null;
			}

			try
			{
				if (expr.FirstToken(LuaTokenKind.TkPlus) != null)
				{
					return checked(a + b);
				}

				if (expr.FirstToken(LuaTokenKind.TkMinus) != null)
				{
					return checked(a - b);
				}

				if (expr.FirstToken(LuaTokenKind.TkMul) != null)
				{
					return checked(a * b);
				}
			}
			catch (OverflowException)
			{
				return null;
			}

			return null;
		}

		if (expr?.SyntaxKind != LiteralExpr)
		{
			return null;
		}

		var token = expr.ChildTokens().FirstOrDefault();
		if (token?.TokenKind == LuaTokenKind.TkInt && token.Text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
			ulong.TryParse(token.Text.AsSpan(2), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var hex) && hex <= long.MaxValue)
		{
			return (long)hex;
		}

		if (token?.TokenKind == LuaTokenKind.TkFloat && double.TryParse(token.Text, System.Globalization.NumberStyles.Float,
			System.Globalization.CultureInfo.InvariantCulture, out var d) && d >= long.MinValue && d < 9223372036854775808d && d == Math.Truncate(d))
		{
			return (long)d;
		}

		if (token?.TokenKind is LuaTokenKind.TkString or LuaTokenKind.TkLongString)
		{
			return MemberToken(token).Name;
		}

		var key = Constant(token);
		return key is string or long or bool ? key : null;
	}

	private object IndexKey(SyntaxNode expr)
	{
		return expr.FirstToken(LuaTokenKind.TkName)?.Text ?? LiteralKey(Operands(expr).ElementAtOrDefault(1));
	}

	// A literal integer is an exact slot, not an index signature for all numbers.
	private static object FieldKey(ObjectField f)
	{
		return f.Name ??
			(f.KeyType is LiteralType literal && literal.Value is long or bool ? literal.Value : null);
	}

	private static LuaType ExactKeyType(object key)
	{
		return key switch
		{
			long => LuaType.Integer, bool => LuaType.Boolean, string => LuaType.String, _ => LuaType.Unknown,
        };
	}

	private static ObjectField ExactField(object key, LuaType value, bool optional = false)
	{
		return new(key as string, value, optional, key is long or bool ? new LiteralType(key) : null);
	}

	private static ObjectType WriteField(ObjectType obj, object key, LuaType value, SyntaxToken declaration = null, object constant = null)
	{
		var own    = obj.OwnKeys?.ToHashSet() ?? obj.Fields.Where(f => f.Name != null).Select(f => f.Name).ToHashSet();
		var fields = obj.Fields.Where(f => !Equals(FieldKey(f), key)).ToList();
		if (value.Equals(LuaType.Nil))
		{
			if (key is string name)
			{
				own.Remove(name);
			}

			if (obj.PrototypeFields.FirstOrDefault(f => Equals(FieldKey(f), key)) is { } inherited)
			{
				fields.Add(inherited);
			}
		}
		else
		{
			if (key is string name)
			{
				own.Add(name);
			}

			var definition = obj.Fields.FirstOrDefault(f => Equals(FieldKey(f), key))?.Definition ?? declaration;
			fields.Add(key is string field ? new(field, value) { Definition = definition, Constant = constant, } : ExactField(key, value));
		}

		// A deleted key is not an own field; __index must still be allowed to resolve it.
		var cleared = obj.ClearedKeys;
		if (value.Equals(LuaType.Nil) || cleared?.Contains(key) == true)
		{
			var updated = cleared?.ToHashSet() ?? new HashSet<object>();
			if (value.Equals(LuaType.Nil))
			{
				updated.Add(key);
			}
			else
			{
				updated.Remove(key);
			}

			cleared = updated.Count == 0 ? null : updated;
		}

		return new(fields)
		{
			OwnKeys  = own, ClearedKeys            = cleared, Metatable             = obj.Metatable, PrototypeFields = obj.PrototypeFields,
			NewIndex = obj.NewIndex, CallSignature = obj.CallSignature, IndexesSelf = obj.IndexesSelf,
		};
	}
}
