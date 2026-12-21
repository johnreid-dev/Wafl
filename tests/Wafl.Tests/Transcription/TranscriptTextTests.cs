using Wafl.Transcription;

namespace Wafl.Tests.Transcription;

public class TranscriptTextTests
{
    [Theory]
    [InlineData("Hello there", "Hello there.")]
    [InlineData("I have 3", "I have 3.")]
    [InlineData("Is that right?", "Is that right?")]
    [InlineData("Stop!", "Stop!")]
    [InlineData("Done.", "Done.")]
    [InlineData("He said \"yes\"", "He said \"yes\"")] // closing quote: leave alone
    [InlineData("(an aside)", "(an aside)")]
    [InlineData("", "")]
    public void EnsureTerminalPunctuation_FillsOnlyMissingEndings(string input, string expected)
    {
        TranscriptText.EnsureTerminalPunctuation(input).Should().Be(expected);
    }

    [Theory]
    [InlineData("Do we need to restart")]
    [InlineData("Can you check this")]
    [InlineData("How long will it take")]
    [InlineData("Okay, is this working")]
    [InlineData("I think that's fine. Should we continue")]
    [InlineData("I've reviewed 66 clips. How many do we need")]
    [InlineData("Already?  So, CAN WE use .NET 10")]
    [InlineData("Thanks!\nWould this work on 3.5")]
    [InlineData("What's the plan")]
    [InlineData("Where’s the file")]
    [InlineData("Yeah, well, are we ready")]
    [InlineData("Am I missing anything")]
    [InlineData("Is the build broken")]
    [InlineData("Are the tests passing")]
    [InlineData("Does the installer work")]
    [InlineData("Does anyone know why")]
    [InlineData("Was it like this before")]
    [InlineData("Can the user undo it")]
    [InlineData("Which one should we use")]
    [InlineData("Should we ship it, or wait")]
    [InlineData("What's happening")]
    [InlineData("What do you think is wrong")]
    [InlineData("What's the reason the build is failing")]
    [InlineData("What's wrong with the test that is failing")]
    public void EnsureTerminalPunctuation_RecognisesDirectQuestions(string input)
    {
        TranscriptText.EnsureTerminalPunctuation(input).Should().Be(input + "?");
    }

    [Theory]
    [InlineData("Do we need to restart.")]
    [InlineData("Can you check this!")]
    [InlineData("Is that right,")]
    [InlineData("How many do we need?")]
    public void EnsureTerminalPunctuation_RespectsModelPunctuation(string input)
    {
        TranscriptText.EnsureTerminalPunctuation(input).Should().Be(input);
    }

    [Theory]
    [InlineData("Can we do that? I think so")]
    [InlineData("I wonder whether we should continue")]
    [InlineData("Which works reasonably well")]
    [InlineData("When I look at the results, it seems fine")]
    [InlineData("Yeah, do it")]
    [InlineData("Do that first")]
    [InlineData("How long it takes depends on the model")]
    [InlineData("What island life taught me")]
    [InlineData("What's interesting is that it works on the CPU")]
    [InlineData("What's more, the tests pass")]
    [InlineData("What is needed is a restart")]
    [InlineData("What was said was wrong")]
    [InlineData("What would help is a restart")]
    [InlineData("Who’s on call is up to you")]
    [InlineData("Should you need anything, let me know")]
    [InlineData("Should the build fail, tell me")]
    [InlineData("Do these first")]
    [InlineData("Which is what I meant")]
    public void EnsureTerminalPunctuation_LeavesStatementsAndCommandsAsStatements(string input)
    {
        TranscriptText.EnsureTerminalPunctuation(input).Should().Be(input + ".");
    }

    [Fact]
    public void Clean_TrimsAndStripsLeadingPunctuation()
    {
        TranscriptText.Clean("  - Hello there  ").Should().Be("Hello there");
    }
}
