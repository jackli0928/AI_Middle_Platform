namespace AiBot.Domain;

// A read model: joining a generic ULD reference never changes its airline scope or verification status.
public sealed class AirlineAircraftSizeRuleSet
{
    public string AirlineCode { get; }
    public string AircraftType { get; }
    public string AircraftCategory { get; }
    public IReadOnlyList<AirlineSizeRule> AirlineRules { get; }
    public IReadOnlyList<AirlineSizeRule> GenericUldReferences { get; }

    private AirlineAircraftSizeRuleSet(string airlineCode, string aircraftType, string aircraftCategory,
        IReadOnlyList<AirlineSizeRule> airlineRules, IReadOnlyList<AirlineSizeRule> genericUldReferences)
    {
        AirlineCode = airlineCode;
        AircraftType = aircraftType;
        AircraftCategory = aircraftCategory;
        AirlineRules = airlineRules;
        GenericUldReferences = genericUldReferences;
    }

    public AirlineAircraftSizeRuleSet Select(IReadOnlyList<AirlineSizeRule> airlineRules,
        IReadOnlyList<AirlineSizeRule> genericUldReferences) =>
        new(AirlineCode, AircraftType, AircraftCategory, airlineRules, genericUldReferences);

    public static IReadOnlyList<AirlineAircraftSizeRuleSet> Build(IEnumerable<AirlineSizeRule> source)
    {
        var rows = source.ToList();
        var generic = rows.Where(x => x.AirlineCode.Length == 0 && x.LimitType == "uld").ToList();
        var attached = new HashSet<Guid>();
        var result = new List<AirlineAircraftSizeRuleSet>();

        foreach (var group in rows.Where(x => x.AirlineCode.Length > 0)
            .GroupBy(x => (x.AirlineCode, Type: NormalizeAircraftType(x.AircraftType), x.AircraftCategory)))
        {
            var plates = group.Key.Type.Length == 0 ? new List<AirlineSizeRule>() : generic.Where(x =>
                IsGenericReferenceFor(x.AircraftType, group.First().AircraftType)
                && x.AircraftCategory == group.Key.AircraftCategory).ToList();
            foreach (var plate in plates) attached.Add(plate.Id);
            result.Add(new AirlineAircraftSizeRuleSet(group.Key.AirlineCode, group.First().AircraftType,
                group.Key.AircraftCategory, group.ToList(), plates));
        }

        foreach (var group in rows.Where(x => x.AirlineCode.Length == 0 &&
                (x.LimitType != "uld" || !attached.Contains(x.Id)))
            .GroupBy(x => (Type: NormalizeAircraftType(x.AircraftType), x.AircraftCategory)))
        {
            var all = group.ToList();
            result.Add(new AirlineAircraftSizeRuleSet("", all.First().AircraftType,
                group.Key.AircraftCategory, all.Where(x => x.LimitType != "uld").ToList(),
                all.Where(x => x.LimitType == "uld").ToList()));
        }

        return result.OrderBy(x => x.AirlineCode.Length == 0).ThenBy(x => x.AirlineCode)
            .ThenBy(x => x.AircraftCategory).ThenBy(x => NormalizeAircraftType(x.AircraftType)).ToList();
    }

    public static string NormalizeAircraftType(string aircraftType) =>
        new(aircraftType.Where(char.IsAsciiLetterOrDigit).Select(char.ToUpperInvariant).ToArray());

    public static bool IsGenericReferenceFor(string genericAircraftType, string airlineAircraftType)
    {
        var generic = NormalizeAircraftType(genericAircraftType);
        var airline = NormalizeAircraftType(airlineAircraftType);
        if (generic.Length == 0) return false;
        if (generic == airline) return true;
        // A family code may reference a specific variant in either source. Two different
        // variants must not be joined just because they share a family prefix.
        static bool Family(string value) => value.Length == 4 && value[0] is 'A' or 'B'
            && value.Skip(1).All(char.IsAsciiDigit);
        return Family(generic) && airline.StartsWith(generic, StringComparison.Ordinal)
            || Family(airline) && generic.StartsWith(airline, StringComparison.Ordinal);
    }
}
