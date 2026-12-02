using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using UniversalPOS.Application.Common;
using Xunit;

namespace UniversalPOS.Tests;

public class LocalizationTests
{
    private static string? FindSolutionRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "UniversalPOS.Desktop", "Resources"))) return dir.FullName;
            dir = dir.Parent;
        }
        return null;   // the tests run from a place without the sources: nothing to check
    }

    private static Dictionary<string, string> ReadResx(string path) =>
        XDocument.Load(path).Root!.Elements("data")
            .ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? string.Empty);

    [Fact]
    public void Known_service_messages_have_an_english_text()
    {
        Assert.Equal("The username is already taken.", ServiceMessages.TryGetEnglish("اسم المستخدم مستخدم بالفعل."));
        Assert.Equal("You cannot deactivate your own account.", ServiceMessages.Localize("لا يمكنك تعطيل حسابك الحالي.", arabic: false));
    }

    [Fact]
    public void Arabic_mode_keeps_the_message_and_unknown_messages_are_not_changed()
    {
        Assert.Equal("اسم المستخدم مستخدم بالفعل.", ServiceMessages.Localize("اسم المستخدم مستخدم بالفعل.", arabic: true));
        Assert.Equal("Something else happened.", ServiceMessages.Localize("Something else happened.", arabic: false));
    }

    [Fact]
    public void The_parameter_suffix_added_by_ArgumentException_is_ignored()
    {
        var ex = new ArgumentException("يجب اختيار دور صالح.", "newRoleName");

        Assert.Equal("Choose a valid role.", ServiceMessages.Localize(ex.Message, arabic: false));
        Assert.Equal("يجب اختيار دور صالح.", ServiceMessages.Localize(ex.Message, arabic: true));
    }

    [Fact]
    public void Every_arabic_error_message_of_the_account_and_role_services_is_translated()
    {
        string? root = FindSolutionRoot();
        if (root is null) return;

        var files = new[]
        {
            Path.Combine(root, "UniversalPOS.Application", "Authentication", "UserAccountManagementService.cs"),
            Path.Combine(root, "UniversalPOS.Infrastructure", "Security", "RolePermissionManagementService.cs")
        };

        var missing = new List<string>();
        foreach (var file in files.Where(File.Exists))
        {
            foreach (Match match in Regex.Matches(File.ReadAllText(file), "new (?:ArgumentException|InvalidOperationException|UnauthorizedAccessException)\\(\"([^\"]*[\u0600-\u06FF][^\"]*)\""))
            {
                if (ServiceMessages.TryGetEnglish(match.Groups[1].Value) is null) missing.Add(match.Groups[1].Value);
            }
        }

        Assert.True(missing.Count == 0, "No English text for: " + string.Join(" | ", missing));
    }

    [Fact]
    public void English_and_arabic_resource_files_have_the_same_keys_and_no_empty_text()
    {
        string? root = FindSolutionRoot();
        if (root is null) return;

        var english = ReadResx(Path.Combine(root, "UniversalPOS.Desktop", "Resources", "Strings.resx"));
        var arabic = ReadResx(Path.Combine(root, "UniversalPOS.Desktop", "Resources", "Strings.ar.resx"));

        Assert.Empty(english.Keys.Except(arabic.Keys));
        Assert.Empty(arabic.Keys.Except(english.Keys));
        Assert.DoesNotContain(english.Values.Concat(arabic.Values), string.IsNullOrWhiteSpace);
    }

    [Fact]
    public void Every_key_used_in_xaml_exists_in_both_languages()
    {
        string? root = FindSolutionRoot();
        if (root is null) return;

        var english = ReadResx(Path.Combine(root, "UniversalPOS.Desktop", "Resources", "Strings.resx"));
        var arabic = ReadResx(Path.Combine(root, "UniversalPOS.Desktop", "Resources", "Strings.ar.resx"));

        var used = Directory.GetFiles(Path.Combine(root, "UniversalPOS.Desktop"), "*.xaml", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar))
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), @"\{loc:Tr (\w+)\}").Select(m => m.Groups[1].Value))
            .Distinct()
            .ToList();

        Assert.NotEmpty(used);
        Assert.Empty(used.Where(k => !english.ContainsKey(k)));
        Assert.Empty(used.Where(k => !arabic.ContainsKey(k)));
    }

    [Fact]
    public void Numbers_use_english_digits_and_separators_even_for_the_arabic_culture()
    {
        var culture = NumberCulture.WithEnglishDigits(CultureInfo.GetCultureInfo("ar-EG"));

        Assert.Equal("1,234.50", 1234.5m.ToString("N2", culture));
        Assert.Equal("15", 15.ToString(culture));
        Assert.Equal("-7", (-7).ToString(culture));
        Assert.Equal(12.5m, decimal.Parse("12.5", culture));
    }

    [Fact]
    public void Every_resource_key_used_in_the_code_exists_in_both_languages()
    {
        string? root = FindSolutionRoot();
        if (root is null) return;

        var english = ReadResx(Path.Combine(root, "UniversalPOS.Desktop", "Resources", "Strings.resx"));
        var arabic = ReadResx(Path.Combine(root, "UniversalPOS.Desktop", "Resources", "Strings.ar.resx"));

        var used = Directory.GetFiles(Path.Combine(root, "UniversalPOS.Desktop"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar))
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), "AppLanguage\\.R\\(\"([^\"]+)\"\\)").Select(m => m.Groups[1].Value))
            .Distinct()
            .ToList();

        Assert.NotEmpty(used);
        Assert.Empty(used.Where(k => !english.ContainsKey(k)));
        Assert.Empty(used.Where(k => !arabic.ContainsKey(k)));
    }
}
