using System.Linq;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Microsoft.Iris.DecompXml;

internal class XIrisExpressionAttribute : XAttribute, IHasSyntax
{
    public XIrisExpressionAttribute(XName name, ExpressionSyntax valueExpression) : base(name, "")
    {
        Syntax = valueExpression;
        Text = valueExpression.GetText();

        if (Syntax is LiteralExpressionSyntax literalSyntax && uixLiteralKinds.Any(k => literalSyntax.IsKind(k)))
        {
            Value = literalSyntax.Token.ValueText;

            if (literalSyntax.IsKind(SyntaxKind.StringLiteralExpression))
            {
                // Account for the deduplicated double quotes
                StartColumnAdjustment -= 1;
                LengthAdjustment -= 3;
            }
        }
        else
        {
            Value = $"{{{Decompiler.FormatSyntaxNode(Syntax)}}}";
        }
    }

    private static readonly SyntaxKind[] uixLiteralKinds = [
        SyntaxKind.StringLiteralExpression,
        SyntaxKind.TrueLiteralExpression,
        SyntaxKind.FalseLiteralExpression,
        SyntaxKind.NumericLiteralExpression
    ];
    
    public SyntaxNode Syntax { get; }
    
    public SourceText Text { get; }
    
    public int StartColumnAdjustment { get; }

    public int LengthAdjustment { get; }
}
