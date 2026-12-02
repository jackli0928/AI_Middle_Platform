namespace AiBot.Application;

public static class ChatConversation
{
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
