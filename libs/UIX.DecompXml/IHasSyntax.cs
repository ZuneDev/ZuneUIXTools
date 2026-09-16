using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Microsoft.Iris.DecompXml;

internal interface IHasSyntax
{
    SyntaxNode Syntax { get; }
    
    SourceText Text { get; }
    
    /// <summary>
    /// A value added to the start column of the syntax node's text.
    /// Used to adjust the syntax's source span when generating symbols. 
    /// </summary>
    int StartColumnAdjustment { get; }
    
    /// <summary>
    /// A value added to the length of the syntax node's text.
    /// Used to adjust the syntax's source span when generating symbols. 
    /// </summary>
    int LengthAdjustment { get; }
}