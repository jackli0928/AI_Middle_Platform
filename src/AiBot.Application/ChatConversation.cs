namespace AiBot.Application;

public static class ChatConversation
{
    public static IReadOnlyList<(string User, string Assistant)> SelectHistory(
        IEnumerable<(string User, string Assistant, Guid? ReferencedResultId)> recentFirst, Guid? currentResultId)
    {
        var related = currentResultId is { } resultId
            ? recentFirst.TakeWhile(x => x.ReferencedResultId == resultId)
            : recentFirst.TakeWhile(x => x.ReferencedResultId is null
                && !BusinessResultConversation.IsFollowup(x.User) && !QuoteIntent.IsInquiry(x.User));
        return related.Reverse().Select(x => (x.User, x.Assistant)).ToArray();
    }

    public static IReadOnlyList<ChatTurn> CreateTurns(IEnumerable<(string User, string Assistant)> history, string current)
    {
        var turns = new List<ChatTurn>();
        foreach (var (user, assistant) in history.TakeLast(6))
        {
            turns.Add(new ChatTurn("user", user[..Math.Min(user.Length, 1200)]));
            turns.Add(new ChatTurn("assistant", assistant[..Math.Min(assistant.Length, 1200)]));
        }
        turns.Add(new ChatTurn("user", current[..Math.Min(current.Length, 4000)]));
        return turns;
    }
}
