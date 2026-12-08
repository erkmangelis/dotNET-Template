namespace Acme.Notes.Api.UnitTests.Features.Ai;

public sealed class TextChunkerTests
{
    [Fact]
    public void Short_text_is_one_chunk() =>
        Assert.Equal(["A short note."], TextChunker.Split("  A short note.  ", 100, 10));

    [Fact]
    public void Long_text_is_cut_at_paragraph_breaks_first()
    {
        var first = new string('a', 60);
        var second = new string('b', 60);

        var chunks = TextChunker.Split($"{first}\n\n{second}", 100, 0);

        Assert.Equal([first, second], chunks);
    }

    [Fact]
    public void Without_paragraphs_it_cuts_after_a_sentence()
    {
        var chunks = TextChunker.Split("The first sentence is here. The second one is a little longer than that.", 50, 0);

        Assert.Equal("The first sentence is here.", chunks[0]);
        Assert.Equal("The second one is a little longer than that.", chunks[1]);
    }

    [Fact]
    public void Every_chunk_fits_and_no_word_is_cut()
    {
        var words = Enumerable.Range(0, 500).Select(index => $"word{index}").ToList();

        var chunks = TextChunker.Split(string.Join(' ', words), 120, 30);

        Assert.All(chunks, chunk => Assert.True(chunk.Length <= 120));
        Assert.All(chunks.SelectMany(chunk => chunk.Split(' ')), word => Assert.Contains(word, words));
        Assert.Equal(words, chunks.SelectMany(chunk => chunk.Split(' ')).Distinct());
    }

    [Fact]
    public void Each_chunk_repeats_the_end_of_the_one_before()
    {
        var text = string.Join(' ', Enumerable.Range(0, 100).Select(index => $"w{index}"));

        var chunks = TextChunker.Split(text, 100, 30);

        for (var index = 1; index < chunks.Count; index++)
        {
            var firstWord = chunks[index].Split(' ')[0];
            Assert.Contains(firstWord, chunks[index - 1].Split(' '));
        }
    }

    [Fact]
    public void A_word_longer_than_a_chunk_is_cut_hard()
    {
        var chunks = TextChunker.Split(new string('x', 250), 100, 10);

        Assert.All(chunks, chunk => Assert.True(chunk.Length <= 100));
        Assert.True(chunks.Sum(chunk => chunk.Length) >= 250);
    }
}
