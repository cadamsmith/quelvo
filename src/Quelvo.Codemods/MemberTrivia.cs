using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Quelvo.Codemods;

/// <summary>Where a member's own leading comments start, for codemods that remove or replace a member (ADR 0163).</summary>
internal static class MemberTrivia
{
    /// <summary>
    /// The position of the member's first comment after the last preprocessor directive in its leading trivia, or the
    /// member's own start when it has no comment there. A <c>#region</c>, <c>#endregion</c> or <c>#if</c> before a member
    /// belongs to the code around it: removing it with the member unbalances the file (CS1028).
    /// </summary>
    public static int CommentStart(SyntaxNode member)
    {
        var trivia = member.GetLeadingTrivia();
        var lastDirective = -1;
        for (var i = 0; i < trivia.Count; i++)
        {
            if (trivia[i].IsDirective)
            {
                lastDirective = i;
            }
        }

        for (var i = lastDirective + 1; i < trivia.Count; i++)
        {
            if (!trivia[i].IsKind(SyntaxKind.WhitespaceTrivia) && !trivia[i].IsKind(SyntaxKind.EndOfLineTrivia))
            {
                return trivia[i].SpanStart;
            }
        }

        return member.SpanStart;
    }

    /// <summary>
    /// The member's <c>FullSpan</c>, but starting at the line of its own comments when a directive comes before them,
    /// so that removing or copying the member leaves the directive where it was.
    /// </summary>
    public static Microsoft.CodeAnalysis.Text.TextSpan WithoutDirectives(SyntaxNode member)
    {
        if (!member.GetLeadingTrivia().Any(t => t.IsDirective))
        {
            return member.FullSpan;
        }

        var text = member.SyntaxTree.GetText();
        var start = text.Lines.GetLineFromPosition(CommentStart(member)).Start;
        return Microsoft.CodeAnalysis.Text.TextSpan.FromBounds(start, member.FullSpan.End);
    }
}
