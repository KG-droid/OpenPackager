using System.Globalization;
using OpenPackager.Core.Models;

namespace OpenPackager.Core.Services;

public enum ConditionRuleKind
{
    Install, FirstInstall, Upgrade, Uninstall, Remove, Repair, NotRemoving,
    PropertySet, PropertyEquals, PropertyContains, PropertyStartsWith, PropertyEndsWith, PropertyAtLeast, PropertyLessThan,
    FeatureInstalling, FeatureRemoving, FeatureInstalled,
    Windows64Bit, Windows81, WindowsServer, Administrator, Silent, Memory
}

/// <summary>One check in plain terms. <see cref="Name"/> is a property or feature, <see cref="Value"/> what it is compared with.</summary>
public sealed record ConditionRule(ConditionRuleKind Kind, bool Negated = false, string Name = "", string Value = "");

/// <summary>A condition as a list of checks, or its text alone when it is more complicated than that.</summary>
/// <param name="AllowInstalled">Starts with "Installed OR", so a requirement never blocks repairing and removing.</param>
public sealed record ConditionPlan(IReadOnlyList<ConditionRule> Rules, bool Any, bool AllowInstalled);

/// <summary>What happens to the condition in one situation, such as a first install.</summary>
public sealed record ConditionOutcome(string Situation, bool IsTrue);

/// <summary>Turns conditions into checks people can read, and back.</summary>
public sealed class ConditionRules(PackageProject project, string upgradeProperty = "OLDPRODUCTFOUND")
{
    private string FeatureName(string id) => project.Features.FirstOrDefault(f => f.Id == id) is { Title.Length: > 0 } f ? f.Title : id;

    // ---- Between checks and text ----

    /// <summary>Writes a condition. Throws <see cref="FormatException"/> when a check is incomplete.</summary>
    public string Write(ConditionPlan plan)
    {
        var nodes = plan.Rules.Select(ToNode).ToList();
        ConditionNode? all = nodes.Count switch
        {
            0 => null,
            1 => nodes[0],
            // Checks that are themselves two parts joined by AND are merged, as people write them.
            _ => new ConditionJoin(plan.Any ? "OR" : "AND", [.. nodes.SelectMany(n => !plan.Any && n is ConditionJoin { Operator: "AND" } j ? j.Parts : [n])])
        };
        if (all is null) return "";
        return (plan.AllowInstalled ? new ConditionJoin("OR", [new ConditionTerm("Installed"), .. plan.Any && all is ConditionJoin { Operator: "OR" } o ? o.Parts : [all]]) : all).Write();
    }

    private ConditionNode ToNode(ConditionRule rule)
    {
        var node = MsiCondition.Parse(Text(rule))!;
        return !rule.Negated ? node : node is ConditionNot inner ? inner.Inner : new ConditionNot(node);
    }

    private string Text(ConditionRule rule)
    {
        string Name() => rule.Name.Length > 0 && MsiCondition.Parse(rule.Name) is ConditionTerm { IsText: false } ? rule.Name : throw new FormatException("Choose a property or feature.");
        string Quoted() => rule.Value.Contains('"') ? throw new FormatException("A value cannot contain double quotes.") : $"\"{rule.Value}\"";
        string Number() => int.TryParse(rule.Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) ? n.ToString(CultureInfo.InvariantCulture) : throw new FormatException("Enter a whole number.");
        return rule.Kind switch
        {
            ConditionRuleKind.Install => "NOT Installed",
            ConditionRuleKind.FirstInstall => $"NOT Installed AND NOT {upgradeProperty}",
            ConditionRuleKind.Upgrade => upgradeProperty,
            ConditionRuleKind.Uninstall => "REMOVE=\"ALL\" AND NOT UPGRADINGPRODUCTCODE",
            ConditionRuleKind.Remove => "REMOVE=\"ALL\"",
            ConditionRuleKind.Repair => "REINSTALL",
            ConditionRuleKind.NotRemoving => "NOT REMOVE",
            ConditionRuleKind.PropertySet => Name(),
            ConditionRuleKind.PropertyEquals => $"{Name()} = {Quoted()}",
            ConditionRuleKind.PropertyContains => $"{Name()} >< {Quoted()}",
            ConditionRuleKind.PropertyStartsWith => $"{Name()} << {Quoted()}",
            ConditionRuleKind.PropertyEndsWith => $"{Name()} >> {Quoted()}",
            ConditionRuleKind.PropertyAtLeast => $"{Name()} >= {Number()}",
            ConditionRuleKind.PropertyLessThan => $"{Name()} < {Number()}",
            ConditionRuleKind.FeatureInstalling => $"&{Name()} = 3",
            ConditionRuleKind.FeatureRemoving => $"&{Name()} = 2",
            ConditionRuleKind.FeatureInstalled => $"!{Name()} = 3",
            ConditionRuleKind.Windows64Bit => "VersionNT64",
            ConditionRuleKind.Windows81 => "VersionNT >= 603",
            ConditionRuleKind.WindowsServer => "MsiNTProductType > 1",
            ConditionRuleKind.Administrator => "Privileged",
            ConditionRuleKind.Silent => "UILevel < 5",
            _ => $"PhysicalMemory >= {Number()}"
        };
    }

    /// <summary>Finds the checks behind a condition. Returns null when it is not a simple list of them.</summary>
    public ConditionPlan? Read(string text)
    {
        ConditionNode? node;
        try { node = MsiCondition.Parse(text); } catch (FormatException) { return null; }
        if (node is null) return new([], false, false);
        var allowInstalled = false;
        if (node is ConditionJoin { Operator: "OR" } or && or.Parts[0] is ConditionTerm { Text: "Installed", IsText: false })
        {
            allowInstalled = true;
            node = or.Parts.Count == 2 ? or.Parts[1] : new ConditionJoin("OR", [.. or.Parts.Skip(1)]);
        }
        if (Match(node) is { } single) return new([single], false, allowInstalled);
        if (node is not ConditionJoin { Operator: "AND" or "OR" } join) return null;
        var rules = new List<ConditionRule>();
        for (var i = 0; i < join.Parts.Count; i++)
        {
            if (join.Operator == "AND" && i + 1 < join.Parts.Count && Match(new ConditionJoin("AND", [join.Parts[i], join.Parts[i + 1]])) is { } pair) { rules.Add(pair); i++; }
            else if (Match(join.Parts[i]) is { } rule) rules.Add(rule);
            else return null;
        }
        return new(rules, join.Operator == "OR", allowInstalled);
    }

    private ConditionRule? Match(ConditionNode node)
    {
        if (Positive(node) is { } rule) return rule;
        return node is ConditionNot not && Positive(not.Inner) is { } inner ? inner with { Negated = true } : node is ConditionTerm { Text: "Installed", IsText: false } ? new(ConditionRuleKind.Install, true) : null;
    }

    private static readonly ConditionRuleKind[] Fixed =
    [
        ConditionRuleKind.Install, ConditionRuleKind.FirstInstall, ConditionRuleKind.Upgrade, ConditionRuleKind.Uninstall, ConditionRuleKind.Remove, ConditionRuleKind.Repair, ConditionRuleKind.NotRemoving,
        ConditionRuleKind.Windows64Bit, ConditionRuleKind.Windows81, ConditionRuleKind.WindowsServer, ConditionRuleKind.Administrator, ConditionRuleKind.Silent
    ];

    private ConditionRule? Positive(ConditionNode node)
    {
        var text = node.Write();
        foreach (var kind in Fixed) if (MsiCondition.Parse(Text(new(kind)))!.Write() == text) return new(kind);
        // Installed is matched by the caller as the opposite of installing.
        if (node is ConditionTerm { IsText: false, Text: not "Installed" } term && !ConditionTerm.IsNumber(term.Text) && IsPropertyName(term.Text)) return new(ConditionRuleKind.PropertySet, Name: term.Text);
        if (node is not ConditionCompare { Left.IsText: false, IgnoreCase: false } c) return null;
        var (name, value) = (c.Left.Text, c.Right.Text);
        var isNumber = !c.Right.IsText && ConditionTerm.IsNumber(value);
        if (!c.Right.IsText && !isNumber) return null;
        if (name[0] is '&' or '!')
            return c.Operator != "=" ? null : (name[0], value) switch { ('&', "3") => new(ConditionRuleKind.FeatureInstalling, Name: name[1..]), ('&', "2") => new(ConditionRuleKind.FeatureRemoving, Name: name[1..]), ('!', "3") => new(ConditionRuleKind.FeatureInstalled, Name: name[1..]), _ => null };
        if (!IsPropertyName(name)) return null;
        if (name == "PhysicalMemory" && c.Operator == ">=" && isNumber) return new(ConditionRuleKind.Memory, Value: value);
        return (c.Operator, isNumber) switch
        {
            ("=", _) => new(ConditionRuleKind.PropertyEquals, false, name, value),
            ("<>", _) => new(ConditionRuleKind.PropertyEquals, true, name, value),
            ("><", false) => new(ConditionRuleKind.PropertyContains, false, name, value),
            ("<<", false) => new(ConditionRuleKind.PropertyStartsWith, false, name, value),
            (">>", false) => new(ConditionRuleKind.PropertyEndsWith, false, name, value),
            (">=", true) => new(ConditionRuleKind.PropertyAtLeast, false, name, value),
            ("<", true) => new(ConditionRuleKind.PropertyLessThan, false, name, value),
            _ => null
        };
    }

    private static bool IsPropertyName(string text) => char.IsLetter(text[0]) || text[0] == '_';

    // ---- In words ----

    /// <summary>Explains a condition in a sentence.</summary>
    public string Describe(string text)
    {
        ConditionNode? node;
        try { node = MsiCondition.Parse(text); } catch (FormatException ex) { return ex.Message; }
        if (node is null) return "Always.";
        if (Read(text) is not { } plan) return $"When {Phrase(node)}.";
        var checks = string.Join(plan.Any ? ", or " : ", and ", plan.Rules.Select(Phrase));
        return (plan.AllowInstalled ? "Always when repairing or removing, otherwise when " : "When ") + checks + ".";
    }

    private string Phrase(ConditionNode node) => Match(node) is { } rule ? Phrase(rule) : node switch
    {
        ConditionNot n => $"it is not true that {Phrase(n.Inner)}",
        ConditionJoin j => "(" + string.Join(j.Operator switch { "AND" => " and ", "OR" => " or ", "XOR" => " or else ", "EQV" => " exactly when ", _ => " implies " }, j.Parts.Select(Phrase)) + ")",
        ConditionCompare c => $"{Term(c.Left)} {c.Operator switch { "=" => "is", "<>" => "is not", ">" => "is more than", ">=" => "is at least", "<" => "is less than", "<=" => "is at most", "><" => "contains", "<<" => "starts with", _ => "ends with" }} {Term(c.Right)}{(c.IgnoreCase ? ", in capitals or not" : "")}",
        ConditionTerm t => $"{Term(t)} has a value",
        _ => node.Write()
    };

    private string Term(ConditionTerm term) => term.IsText ? $"\"{term.Text}\"" : term.Text[0] switch
    {
        '&' => $"the planned state of feature {FeatureName(term.Text[1..])}", '!' => $"the current state of feature {FeatureName(term.Text[1..])}",
        '$' => $"the planned state of component {term.Text[1..]}", '?' => $"the current state of component {term.Text[1..]}", '%' => $"the environment variable {term.Text[1..]}", _ => term.Text
    };

    public string Phrase(ConditionRule rule)
    {
        var value = $"\"{rule.Value}\"";
        return (rule.Kind, rule.Negated) switch
        {
            (ConditionRuleKind.Install, false) => "the product is being installed or upgraded", (ConditionRuleKind.Install, true) => "the product is already installed",
            (ConditionRuleKind.FirstInstall, false) => "the product is installed for the first time", (ConditionRuleKind.FirstInstall, true) => "it is not a first install",
            (ConditionRuleKind.Upgrade, false) => "an older version is being upgraded", (ConditionRuleKind.Upgrade, true) => "no older version is being upgraded",
            (ConditionRuleKind.Uninstall, false) => "someone uninstalls the product", (ConditionRuleKind.Uninstall, true) => "nobody is uninstalling the product",
            (ConditionRuleKind.Remove, false) => "the product is removed, also by an upgrade", (ConditionRuleKind.Remove, true) => "the product is not being removed",
            (ConditionRuleKind.Repair, false) => "the product is being repaired", (ConditionRuleKind.Repair, true) => "the product is not being repaired",
            (ConditionRuleKind.NotRemoving, false) => "nothing is being removed", (ConditionRuleKind.NotRemoving, true) => "the product or one of its features is being removed",
            (ConditionRuleKind.PropertySet, var no) => $"{rule.Name} {(no ? "is empty" : "has a value")}",
            (ConditionRuleKind.PropertyEquals, var no) => $"{rule.Name} is {(no ? "not " : "")}{value}",
            (ConditionRuleKind.PropertyContains, var no) => $"{rule.Name} {(no ? "does not contain" : "contains")} {value}",
            (ConditionRuleKind.PropertyStartsWith, var no) => $"{rule.Name} {(no ? "does not start" : "starts")} with {value}",
            (ConditionRuleKind.PropertyEndsWith, var no) => $"{rule.Name} {(no ? "does not end" : "ends")} with {value}",
            (ConditionRuleKind.PropertyAtLeast, var no) => $"{rule.Name} is {(no ? "not " : "")}at least {rule.Value}",
            (ConditionRuleKind.PropertyLessThan, var no) => $"{rule.Name} is {(no ? "not " : "")}less than {rule.Value}",
            (ConditionRuleKind.FeatureInstalling, var no) => $"the feature {FeatureName(rule.Name)} is {(no ? "not " : "")}being installed",
            (ConditionRuleKind.FeatureRemoving, var no) => $"the feature {FeatureName(rule.Name)} is {(no ? "not " : "")}being removed",
            (ConditionRuleKind.FeatureInstalled, var no) => $"the feature {FeatureName(rule.Name)} is {(no ? "not " : "")}on the computer already",
            (ConditionRuleKind.Windows64Bit, var no) => $"Windows is {(no ? "not " : "")}64-bit",
            (ConditionRuleKind.Windows81, var no) => no ? "Windows is older than 8.1" : "Windows is 8.1, 10, 11 or newer",
            (ConditionRuleKind.WindowsServer, var no) => $"the computer {(no ? "does not run" : "runs")} Windows Server",
            (ConditionRuleKind.Administrator, var no) => $"setup {(no ? "does not have" : "has")} administrator rights",
            (ConditionRuleKind.Silent, var no) => no ? "setup shows its full wizard" : "setup runs silently or with few windows",
            (ConditionRuleKind.Memory, var no) => $"the computer has {(no ? "less than" : "at least")} {rule.Value} MB of memory",
            _ => ""
        };
    }

    // ---- What it does ----

    /// <summary>Works out the condition for every situation setup can be in, on a current 64-bit Windows with the package's own starting values.</summary>
    public IReadOnlyList<ConditionOutcome> Try(string text)
    {
        var node = MsiCondition.Parse(text);
        var values = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["VersionNT"] = "603", ["VersionNT64"] = "603", ["Msix64"] = "6", ["MsiNTProductType"] = "1", ["Privileged"] = "1", ["AdminUser"] = "1", ["UILevel"] = "5", ["PhysicalMemory"] = "16384", ["ScreenX"] = "1920", ["ScreenY"] = "1080",
            ["ProductName"] = project.Product.Name, ["ProductVersion"] = project.Product.Version, ["Manufacturer"] = project.Product.Manufacturer, ["VersionMsi"] = "5.00", ["WindowsBuild"] = "9600"
        };
        if (project.Product.Architecture == PackageArchitecture.Arm64) values["Arm64"] = "6";
        foreach (var p in project.Properties) values[p.Name] = p.Value;
        foreach (var q in project.SetupQuestions.Where(q => q.HasAnswer && q.Property.Length > 0)) values[q.Property] = q.InitialValue;
        return
        [
            Run("First install", null, "3"), Run("Upgrade from an older version", null, "3", (upgradeProperty, "{old}")), Run("Repair", "3", "3", ("Installed", "1"), ("REINSTALL", "ALL")),
            Run("Uninstall", "3", "2", ("Installed", "1"), ("REMOVE", "ALL")), Run("Removal of this version by a later upgrade", "3", "2", ("Installed", "1"), ("REMOVE", "ALL"), ("UPGRADINGPRODUCTCODE", "{new}"))
        ];

        ConditionOutcome Run(string name, string? installed, string planned, params (string Name, string Value)[] state)
        {
            string? Lookup(string symbol) => symbol[0] switch
            {
                '&' or '!' => project.Features.FirstOrDefault(f => f.Id == symbol[1..]) is not { } f ? "-1" : !(f.InstallByDefault || f.Required) ? symbol[0] == '&' ? "-1" : "2" : symbol[0] == '&' ? planned : installed ?? "2",
                '$' => planned, '?' => installed ?? "2", '%' => null,
                _ => state.FirstOrDefault(s => s.Name == symbol).Value ?? values.GetValueOrDefault(symbol)
            };
            return new(name, node is null || node.Evaluate(Lookup));
        }
    }
}
