using System.Text.RegularExpressions;

namespace Wafl.Transcription;

/// <summary>
/// Clean-up applied to every raw transcript before it reaches the pipeline.
/// </summary>
internal static partial class TranscriptText
{
    /// <summary>Trims the transcript and strips stray leading punctuation (see <see cref="StripLeadingSentencePunctuation"/>).</summary>
    public static string Clean(string transcript) => StripLeadingSentencePunctuation(transcript.Trim());

    /// <summary>
    /// Parakeet sometimes leaves the last sentence unfinished. Supply its missing punctuation
    /// without overriding the model's own punctuation, closing quotes or brackets.
    /// </summary>
    public static string EnsureTerminalPunctuation(string transcript)
    {
        if (transcript.Length == 0 || !char.IsLetterOrDigit(transcript[^1]))
        {
            return transcript;
        }

        // Require whitespace after a sentence boundary so "Can we use .NET 10" and
        // "Is this version 3.5" keep their question opening.
        int start = transcript.Length - 1;
        while (start > 0 && !(char.IsWhiteSpace(transcript[start]) && transcript[start - 1] is '.' or '!' or '?'))
        {
            start--;
        }

        return transcript + (QuestionOpening().IsMatch(transcript.AsSpan(start).TrimStart()) ? "?" : ".");
    }

    // Match direct questions, allowing conversational lead-ins. A question word alone is
    // ambiguous ("Which works well"), and "Do it" and "Do these first" are commands. Two openings
    // also start statements: "Should you need it, ..." (a comma, unless it's ", or ...") and
    // "What's interesting is ..." (a second verb, unless "that is", "it was" and the like put it in
    // a clause of its own; "What's the ..." is always a question).
    [GeneratedRegex("""
        \A (?:(?:okay|ok|so|yeah|right|well|oh|but|and|or|now|then|sorry|also),?\s+)*
        (?:
            (?:can|could|would|will|did|is|does|has|was)\s+
            (?:you|we|I|they|he|she|it|this|that|there|these|those|the|an?|my|your|our|his|her|their|any(?:one|body|thing)?|every(?:one|body|thing)|some(?:one|body|thing))
          | should\s+(?:you|we|I|they|he|she|it|this|that|there|these|those|the|any(?:one|body|thing)|my|your|our|their)\b
            (?!.*,(?!\s*or\b))
          | (?:do|shall|have)\s+(?:you|we|I|they)
          | (?:are|were)\s+(?:we|you|they|there|these|those|the|any|all|my|your|our|their)
          | am\s+I
          | which\s+(?:\w+\s+){0,2}(?:do|did|can|could|would|should|will)\s+(?:you|we|I|they)
          | (?:
                (?:how(?:\s+(?:many|much|long))?|what|why|where|when|who)\s+
                (?:do|does|did|can|could|would|should|will|is|are|was|were|has|have)
              | (?:what|where|how|who)['’]s
            )\b
            (?!\s+(?:more|worse|better),)
            (?!\s+(?!(?:you|we|I|they|he|she|it|this|that|there|these|those|the|an?|my|your|our|his|her|their)\b)
                .*(?<!\b(?:you|we|they|he|she|it|this|that|there|which|who|what|why|where|when|how)\s+)\b(?:is|are|was|were)\b)
        )\b
        """, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex QuestionOpening();

    /// <summary>
    /// Drops a leading run of whitespace, full stops, commas, ellipses and dialogue dashes from a
    /// transcript while leaving an intentional leading letter, digit, currency symbol, quote or bracket
    /// untouched. A transcript that is nothing but such punctuation collapses to an empty string.
    /// </summary>
    /// <remarks>
    /// The dash case comes from subtitle-style training data, where a line opening with "- " marks a
    /// speaker turn, so a clip can come back as "- Hello…". A dash is only stripped when
    /// whitespace (or the end of the text) follows it, so a dictated negative number ("-5 degrees")
    /// survives.
    /// </remarks>
    internal static string StripLeadingSentencePunctuation(string transcript)
    {
        int start = 0;
        while (start < transcript.Length && IsLeadingStrippable(transcript, start))
        {
            start++;
        }

        // Stryker disable once all : transcript[0..] is value-identical to transcript (equivalent mutant)
        return start == 0 ? transcript : transcript[start..];
    }

    private static bool IsLeadingStrippable(string transcript, int index)
    {
        char c = transcript[index];
        if (char.IsWhiteSpace(c) || c is '.' or ',' or '…')
        {
            return true;
        }

        return IsDash(c) && (index + 1 == transcript.Length || char.IsWhiteSpace(transcript[index + 1]));
    }

    private static bool IsDash(char c) => c is '-' or '–' or '—';
}
