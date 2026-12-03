using System.Text.Json.Serialization;

namespace Midway.Client.Expressions;

/// <summary>A node of a parsed filter or rule condition.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(AndNode), "and")]
[JsonDerivedType(typeof(OrNode), "or")]
[JsonDerivedType(typeof(NotNode), "not")]
[JsonDerivedType(typeof(CondNode), "cond")]
[JsonDerivedType(typeof(TextNode), "text")]
public abstract record ExprNode;

/// <summary>All children must match.</summary>
/// <param name="Children">The operands.</param>
public sealed record AndNode(IReadOnlyList<ExprNode> Children) : ExprNode;

/// <summary>At least one child must match.</summary>
/// <param name="Children">The operands.</param>
public sealed record OrNode(IReadOnlyList<ExprNode> Children) : ExprNode;

/// <summary>The child must not match.</summary>
/// <param name="Child">The operand.</param>
public sealed record NotNode(ExprNode Child) : ExprNode;

/// <summary>A comparison of one field with a value.</summary>
/// <param name="Field">Canonical field name, see <see cref="Fields"/>.</param>
/// <param name="Key">Header, query parameter or JSON path for fields that take one.</param>
/// <param name="Op">One of <c>: = != &gt; &gt;= &lt; &lt;= ~</c>.</param>
/// <param name="Value">The value to compare with.</param>
public sealed record CondNode(string Field, string? Key, string Op, string Value) : ExprNode;

/// <summary>Free text, searched in method, URL, headers and bodies.</summary>
/// <param name="Value">The text.</param>
public sealed record TextNode(string Value) : ExprNode;
