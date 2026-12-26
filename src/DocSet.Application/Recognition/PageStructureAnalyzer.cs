namespace DocSet.Application.Recognition;

public sealed class PageStructureAnalyzer : IPageStructureAnalyzer
{
    public RecognizedPage Analyze(RecognizedPage page)
    {
        var blocks = page.Blocks.Select((block, index) => block with
        {
            Role = block.Region?.Y >= .88 ? PageBlockRole.Footer :
                index < 5 && block.Region?.Y < .35 && IsHeading(block.Text) ? PageBlockRole.Heading : PageBlockRole.Body
        }).ToArray();
        return page with { Blocks = blocks };
    }

    private static bool IsHeading(string text)
    {
        int letters = text.Count(char.IsLetter);
        return letters >= 4 && text.Count(char.IsUpper) * 4 >= letters * 3;
    }
}
