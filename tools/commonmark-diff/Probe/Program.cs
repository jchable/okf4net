// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Reflection;
using System.Text;
using System.Text.Json;
using OKF4net;

namespace CommonmarkDiff;

internal static class Program
{
    private static void Main()
    {
        Console.InputEncoding = Encoding.UTF8;
        // The probe lives outside the solution. Reflection keeps its access to the
        // production outline out of the shipped assembly's friend declarations.
        var extract = typeof(LinkScanner).GetMethod("ExtractOutline", BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("The Markdown outline entry point was not found.");
        var bodies = JsonSerializer.Deserialize<string[]>(Console.In.ReadToEnd())
            ?? throw new InvalidOperationException("Expected an array of Markdown bodies.");
        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

        foreach (var body in bodies)
        {
            var outline = extract.Invoke(null, [body, Type.Missing])
                ?? throw new InvalidOperationException("The Markdown outline was null.");
            Console.WriteLine(JsonSerializer.Serialize(outline, outline.GetType(), options));
        }
    }
}
