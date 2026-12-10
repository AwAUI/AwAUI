namespace MarkupCookbook;

public sealed record TaskEntry(int Id, string Title, string Priority, bool Done);

public sealed record OrderRecord(string Code, string Customer, decimal Amount, string Status);

public sealed record RecipeMeta(string Id, string Number, string Title, string Tagline);
