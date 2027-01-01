namespace AwAUI.Tailwind.UnitTests;

public class IncrementalVariantTests
{
    const string Entry = "@import \"tailwindcss\"; @custom-variant hot (&:hover);";

    [Fact]
    public void Interleaved_variant_ranks_and_compounds_match_a_single_stable_sort()
    {
        var c = TailwindCompiler.Create(Entry);
        var actual = new List<string>();
        var inputs = new List<string>();
        void Add(params string[] batch)
        {
            inputs.AddRange(batch);
            foreach (var r in c.AddCandidates(batch).Rules) actual.Insert(r.Index, r.Candidate);
        }
        Add("grid", "hot:hover:p-2", "group-hover:mt-4", "[&:focus]:flex", "hover:md:p-4", "max-lg:underline");
        for (int i = 170; i >= 0; i--)
        {
            _ = c.CandidateToCss($"data-[q={i}]:p-2");
            Add($"data-[q={i}]:mt-4", $"hover:data-[q={i}]:flex");
        }
        Add("@sm:p-4", "sm:p-4", "hover:focus:p-1", "min-[32rem]:mt-1", "[&>div]:bg-blue-500");
        Add(Enumerable.Range(1, 80).Select(i => $"aria-[e={i}]:hidden").ToArray());
        Assert.Equal(TailwindCompiler.Create(Entry).AddCandidates(inputs).Rules.Select(r => r.Candidate), actual);
        Assert.Equal(TailwindCompiler.Create(Entry).Build(inputs), c.Build([]));
    }
}
