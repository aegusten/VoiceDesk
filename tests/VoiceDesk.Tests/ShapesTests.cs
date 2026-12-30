using System.Text.Json;

namespace VoiceDesk.Tests;

public class ShapesTests
{
    // The picture of this screen is 1920 x 1080, so the last pixel is 1919, 1079.
    private static readonly View View = new(new ScreenBox(0, 0, 2560, 1440), 1920);

    private static List<Shape> Good(string json)
    {
        List<Shape>? shapes = Shapes.Parse(Json.In(json), View, out string problem);
        Assert.True(shapes != null, problem);
        Assert.Equal("", problem);
        return shapes!;
    }

    /// <summary>The problem text of an input that must be refused.</summary>
    private static string Bad(string json)
    {
        List<Shape>? shapes = Shapes.Parse(Json.In(json), View, out string problem);
        Assert.Null(shapes);
        Assert.False(string.IsNullOrWhiteSpace(problem), "A refused input must say why.");
        return problem;
    }

    private static string One(string shape) => "{\"shapes\":[" + shape + "]}";

    private static string Many(int count) =>
        "{\"shapes\":[" + string.Join(",", Enumerable.Repeat("{\"kind\":\"box\",\"region\":[1,1,9,9]}", count)) + "]}";

    // ---- each kind

    [Fact]
    public void An_arrow_parses()
    {
        var shapes = Good(One("""{"kind":"arrow","from":[10,20],"to":[300,400],"color":"yellow"}"""));
        Assert.Equal(new Shape[] { new Arrow(10, 20, 300, 400, "yellow") }, shapes);
    }

    [Fact]
    public void A_box_parses()
    {
        var shapes = Good(One("""{"kind":"box","region":[5,6,70,80],"color":"green"}"""));
        Assert.Equal(new Shape[] { new Box(5, 6, 70, 80, "green") }, shapes);
    }

    [Fact]
    public void A_note_parses()
    {
        var shapes = Good(One("""{"kind":"note","at":[100,200],"text":"Click here","color":"white"}"""));
        Assert.Equal(new Shape[] { new Label(100, 200, "Click here", "white") }, shapes);
    }

    [Fact]
    public void Shapes_keep_the_order_they_were_given_in()
    {
        var shapes = Good("""
            {"shapes":[
              {"kind":"note","at":[1,2],"text":"a"},
              {"kind":"arrow","from":[3,4],"to":[5,6]},
              {"kind":"box","region":[7,8,9,10]}
            ]}
            """);
        Assert.Equal(new Shape[] { new Label(1, 2, "a", "red"), new Arrow(3, 4, 5, 6, "red"), new Box(7, 8, 9, 10, "red") }, shapes);
    }

    // ---- colors

    [Theory]
    [InlineData("""{"kind":"arrow","from":[1,1],"to":[2,2]}""")]
    [InlineData("""{"kind":"box","region":[1,1,2,2]}""")]
    [InlineData("""{"kind":"note","at":[1,1],"text":"x"}""")]
    [InlineData("""{"kind":"box","region":[1,1,2,2],"color":null}""")]
    public void A_shape_without_a_color_is_red(string shape)
    {
        Assert.Equal("red", Good(One(shape))[0].Color);
    }

    [Theory]
    [InlineData("red")]
    [InlineData("yellow")]
    [InlineData("green")]
    [InlineData("blue")]
    [InlineData("white")]
    public void Every_named_color_is_taken(string color)
    {
        Assert.Equal(color, Good(One($$"""{"kind":"box","region":[1,1,2,2],"color":"{{color}}"}"""))[0].Color);
    }

    [Fact]
    public void Kind_and_color_may_be_written_in_any_case()
    {
        var shapes = Good(One("""{"kind":"Arrow","from":[1,1],"to":[2,2],"color":"BLUE"}"""));
        Assert.Equal(new Shape[] { new Arrow(1, 1, 2, 2, "blue") }, shapes);
    }

    [Theory]
    [InlineData("\"pink\"", "pink")]
    [InlineData("\"\"", "\"\"")]
    [InlineData("5", "5")]
    [InlineData("[\"red\"]", "red")]
    public void An_unknown_color_is_refused_with_the_list_of_colors(string color, string named)
    {
        string problem = Bad("""{"shapes":[{"kind":"box","region":[1,1,2,2]},{"kind":"box","region":[1,1,2,2],"color":""" + color + "}]}");
        Assert.StartsWith("Shape 2: ", problem);
        Assert.Contains("color", problem);
        Assert.Contains(named, problem);
        Assert.Contains("red, yellow, green, blue or white", problem);
    }

    // ---- how many

    [Theory]
    [InlineData(1)]
    [InlineData(20)]
    public void One_to_twenty_shapes_are_taken(int count)
    {
        Assert.Equal(count, Good(Many(count)).Count);
    }

    [Fact]
    public void An_empty_list_is_refused()
    {
        string problem = Bad("""{"shapes":[]}""");
        Assert.Contains("empty", problem);
        Assert.Contains("1 to 20", problem);
    }

    [Fact]
    public void More_than_twenty_shapes_are_refused()
    {
        string problem = Bad(Many(21));
        Assert.Contains("21", problem);
        Assert.Contains("1 to 20", problem);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"shapes":null}""")]
    [InlineData("""{"shapes":"arrow"}""")]
    [InlineData("""{"shapes":7}""")]
    [InlineData("""{"shapes":{"kind":"box","region":[1,1,2,2]}}""")]
    [InlineData("""{"shape":[{"kind":"box","region":[1,1,2,2]}]}""")]
    public void Input_without_a_list_of_shapes_is_refused(string json)
    {
        Assert.Contains("\"shapes\"", Bad(json));
    }

    // ---- kind

    [Theory]
    [InlineData("5")]
    [InlineData("\"arrow\"")]
    [InlineData("null")]
    [InlineData("[1,2]")]
    public void An_entry_that_is_not_an_object_is_refused(string entry)
    {
        string problem = Bad(One(entry));
        Assert.StartsWith("Shape 1: ", problem);
        Assert.Contains("kind", problem);
    }

    [Theory]
    [InlineData("""{"from":[1,1],"to":[2,2]}""", "missing")]
    [InlineData("""{"kind":null,"from":[1,1],"to":[2,2]}""", "missing")]
    [InlineData("""{"kind":"circle","at":[1,1]}""", "circle")]
    [InlineData("""{"kind":"","at":[1,1]}""", "\"\"")]
    [InlineData("""{"kind":3,"at":[1,1]}""", "3")]
    public void A_missing_or_unknown_kind_is_refused_with_the_list_of_kinds(string shape, string named)
    {
        string problem = Bad(One(shape));
        Assert.StartsWith("Shape 1: ", problem);
        Assert.Contains("kind", problem);
        Assert.Contains(named, problem);
        Assert.Contains("arrow, box or note", problem);
    }

    // ---- numbers

    [Fact]
    public void Decimal_numbers_are_rounded_to_the_nearest_pixel()
    {
        var shapes = Good(One("""{"kind":"arrow","from":[10.4,20.5],"to":[299.5,400.49]}"""));
        Assert.Equal(new Shape[] { new Arrow(10, 21, 300, 400, "red") }, shapes);
    }

    [Fact]
    public void Rounding_comes_before_the_check_against_the_picture()
    {
        // -0.4 is pixel 0 and 1919.4 is the last pixel. 1919.5 is one too far.
        Good(One("""{"kind":"arrow","from":[-0.4,-0.4],"to":[1919.4,1079.4]}"""));
        Assert.Contains("outside", Bad(One("""{"kind":"arrow","from":[0,0],"to":[1919.5,5]}""")));
        Assert.Contains("outside", Bad(One("""{"kind":"arrow","from":[-0.5,0],"to":[9,9]}""")));
    }

    [Theory]
    [InlineData("1e999")]
    [InlineData("-1e999")]
    [InlineData("1e300")]
    [InlineData("99999999999")]
    [InlineData("-99999999999")]
    public void A_number_too_big_for_any_screen_is_outside_and_does_not_break_the_reader(string number)
    {
        string problem = Bad(One("""{"kind":"note","text":"x","at":[""" + number + ",5]}"));
        Assert.StartsWith("Shape 1: ", problem);
        Assert.Contains("outside", problem);
    }

    // ---- arrow

    [Theory]
    [InlineData("""{"kind":"arrow","to":[2,2]}""", "from")]
    [InlineData("""{"kind":"arrow","from":[1,1]}""", "to")]
    [InlineData("""{"kind":"arrow","from":null,"to":[2,2]}""", "from")]
    [InlineData("""{"kind":"arrow","from":[1],"to":[2,2]}""", "from")]
    [InlineData("""{"kind":"arrow","from":[1,1,1],"to":[2,2]}""", "from")]
    [InlineData("""{"kind":"arrow","from":[],"to":[2,2]}""", "from")]
    [InlineData("""{"kind":"arrow","from":"1,1","to":[2,2]}""", "from")]
    [InlineData("""{"kind":"arrow","from":{"x":1,"y":1},"to":[2,2]}""", "from")]
    [InlineData("""{"kind":"arrow","from":[1,1],"to":["2",2]}""", "to")]
    [InlineData("""{"kind":"arrow","from":[1,1],"to":[2,null]}""", "to")]
    [InlineData("""{"kind":"arrow","from":[1,1],"to":[true,2]}""", "to")]
    public void An_arrow_needs_both_ends_as_two_numbers(string shape, string part)
    {
        string problem = Bad(One(shape));
        Assert.StartsWith("Shape 1: ", problem);
        Assert.Contains("arrow", problem);
        Assert.Contains($"\"{part}\"", problem);
        Assert.Contains("[x, y]", problem);
    }

    [Theory]
    [InlineData("[1920,5]", "[9,9]", "from")]
    [InlineData("[5,1080]", "[9,9]", "from")]
    [InlineData("[-1,5]", "[9,9]", "from")]
    [InlineData("[5,-1]", "[9,9]", "from")]
    [InlineData("[9,9]", "[1920,5]", "to")]
    [InlineData("[9,9]", "[5,1080]", "to")]
    [InlineData("[9,9]", "[-1,5]", "to")]
    public void An_arrow_end_outside_the_picture_is_refused(string from, string to, string part)
    {
        string problem = Bad(One($$"""{"kind":"arrow","from":{{from}},"to":{{to}}}"""));
        Assert.StartsWith("Shape 1: ", problem);
        Assert.Contains($"\"{part}\"", problem);
        Assert.Contains("outside", problem);
        Assert.Contains("1920 by 1080", problem);
    }

    [Fact]
    public void The_corners_of_the_picture_are_inside()
    {
        var shapes = Good(One("""{"kind":"arrow","from":[0,0],"to":[1919,1079]}"""));
        Assert.Equal(new Shape[] { new Arrow(0, 0, 1919, 1079, "red") }, shapes);
    }

    [Fact]
    public void An_arrow_that_goes_nowhere_is_refused()
    {
        string problem = Bad(One("""{"kind":"arrow","from":[7,8],"to":[7.2,8.4]}"""));
        Assert.StartsWith("Shape 1: ", problem);
        Assert.Contains("same point", problem);
    }

    // ---- box

    [Theory]
    [InlineData("""{"kind":"box"}""")]
    [InlineData("""{"kind":"box","region":null}""")]
    [InlineData("""{"kind":"box","region":[1,1,9]}""")]
    [InlineData("""{"kind":"box","region":[1,1,9,9,9]}""")]
    [InlineData("""{"kind":"box","region":"1,1,9,9"}""")]
    [InlineData("""{"kind":"box","region":[1,1,"9",9]}""")]
    [InlineData("""{"kind":"box","region":[[1,1],[9,9]]}""")]
    [InlineData("""{"kind":"box","from":[1,1],"to":[9,9]}""")]
    public void A_box_needs_a_region_of_four_numbers(string shape)
    {
        string problem = Bad(One(shape));
        Assert.StartsWith("Shape 1: ", problem);
        Assert.Contains("box", problem);
        Assert.Contains("\"region\"", problem);
        Assert.Contains("[x0, y0, x1, y1]", problem);
    }

    [Theory]
    [InlineData("[5,5,5,9]")]
    [InlineData("[5,5,9,5]")]
    [InlineData("[9,5,5,9]")]
    [InlineData("[5,9,9,5]")]
    [InlineData("[5,5,5,5]")]
    public void A_box_needs_its_second_corner_right_of_and_below_the_first(string region)
    {
        string problem = Bad(One($$"""{"kind":"box","region":{{region}}}"""));
        Assert.StartsWith("Shape 1: ", problem);
        Assert.Contains("x1 larger than x0 and y1 larger than y0", problem);
        Assert.Contains(region.Replace(",", ", "), problem);
    }

    [Fact]
    public void The_smallest_box_is_one_pixel_wide_and_high()
    {
        Assert.Equal(new Shape[] { new Box(5, 5, 6, 6, "red") }, Good(One("""{"kind":"box","region":[5,5,6,6]}""")));
    }

    [Theory]
    [InlineData("[-1,5,9,9]")]
    [InlineData("[5,-1,9,9]")]
    [InlineData("[5,5,1920,9]")]
    [InlineData("[5,5,9,1080]")]
    public void A_box_corner_outside_the_picture_is_refused(string region)
    {
        string problem = Bad(One($$"""{"kind":"box","region":{{region}}}"""));
        Assert.StartsWith("Shape 1: ", problem);
        Assert.Contains("\"region\"", problem);
        Assert.Contains("outside", problem);
    }

    [Fact]
    public void A_box_may_cover_the_whole_picture()
    {
        Assert.Equal(new Shape[] { new Box(0, 0, 1919, 1079, "red") }, Good(One("""{"kind":"box","region":[0,0,1919,1079]}""")));
    }

    // ---- note

    [Theory]
    [InlineData("""{"kind":"note","text":"x"}""")]
    [InlineData("""{"kind":"note","text":"x","at":[5]}""")]
    [InlineData("""{"kind":"note","text":"x","at":[5,5,5]}""")]
    [InlineData("""{"kind":"note","text":"x","at":"5,5"}""")]
    [InlineData("""{"kind":"note","text":"x","at":[5,"5"]}""")]
    public void A_note_needs_a_point(string shape)
    {
        string problem = Bad(One(shape));
        Assert.StartsWith("Shape 1: ", problem);
        Assert.Contains("note", problem);
        Assert.Contains("\"at\"", problem);
        Assert.Contains("[x, y]", problem);
    }

    [Theory]
    [InlineData("[1920,5]")]
    [InlineData("[5,1080]")]
    [InlineData("[-3,5]")]
    public void A_note_outside_the_picture_is_refused(string at)
    {
        string problem = Bad(One($$"""{"kind":"note","text":"x","at":{{at}}}"""));
        Assert.StartsWith("Shape 1: ", problem);
        Assert.Contains("\"at\"", problem);
        Assert.Contains("outside", problem);
    }

    [Theory]
    [InlineData("""{"kind":"note","at":[5,5]}""")]
    [InlineData("""{"kind":"note","at":[5,5],"text":null}""")]
    [InlineData("""{"kind":"note","at":[5,5],"text":""}""")]
    [InlineData("""{"kind":"note","at":[5,5],"text":"   "}""")]
    [InlineData("""{"kind":"note","at":[5,5],"text":"\n\t"}""")]
    [InlineData("""{"kind":"note","at":[5,5],"text":12}""")]
    [InlineData("""{"kind":"note","at":[5,5],"text":["Click"]}""")]
    public void A_note_needs_a_text(string shape)
    {
        string problem = Bad(One(shape));
        Assert.StartsWith("Shape 1: ", problem);
        Assert.Contains("\"text\"", problem);
        Assert.Contains("1 to 200", problem);
    }

    [Fact]
    public void A_note_text_may_be_one_to_two_hundred_characters()
    {
        Assert.Equal("x", ((Label)Good(One("""{"kind":"note","at":[5,5],"text":"x"}"""))[0]).Text);

        string longest = new('a', 200);
        Assert.Equal(longest, ((Label)Good(One($$"""{"kind":"note","at":[5,5],"text":"{{longest}}"}"""))[0]).Text);

        string problem = Bad(One($$"""{"kind":"note","at":[5,5],"text":"{{longest}}b"}"""));
        Assert.StartsWith("Shape 1: ", problem);
        Assert.Contains("201", problem);
        Assert.Contains("1 to 200", problem);
    }

    [Fact]
    public void Spaces_around_a_note_text_are_dropped_before_it_is_measured()
    {
        string padded = "  " + new string('a', 200) + "  ";
        var label = (Label)Good(One($$"""{"kind":"note","at":[5,5],"text":"{{padded}}"}"""))[0];
        Assert.Equal(new string('a', 200), label.Text);
    }

    [Fact]
    public void A_note_keeps_text_in_other_alphabets_and_signs_as_it_is()
    {
        var label = (Label)Good(One("""{"kind":"note","at":[5,5],"text":"Нажмите сюда: <Save> & \"OK\""}"""))[0];
        Assert.Equal("Нажмите сюда: <Save> & \"OK\"", label.Text);
    }

    // ---- which shape is named

    [Fact]
    public void The_problem_names_the_shape_by_its_place_in_the_list_counted_from_one()
    {
        string problem = Bad("""
            {"shapes":[
              {"kind":"box","region":[1,1,9,9]},
              {"kind":"note","at":[5,5],"text":"fine"},
              {"kind":"arrow","from":[1,1],"to":[5000,5]}
            ]}
            """);
        Assert.StartsWith("Shape 3: ", problem);
    }

    [Fact]
    public void The_first_wrong_shape_is_the_one_named_and_nothing_is_drawn()
    {
        string problem = Bad("""
            {"shapes":[
              {"kind":"box","region":[1,1,9,9]},
              {"kind":"circle"},
              {"kind":"arrow","from":[1,1],"to":[5000,5]}
            ]}
            """);
        Assert.StartsWith("Shape 2: ", problem);
    }

    [Fact]
    public void Parts_that_are_not_known_are_passed_over()
    {
        var shapes = Good("""{"shapes":[{"kind":"box","region":[1,1,9,9],"width":3,"text":"not for a box"}],"clear":false}""");
        Assert.Equal(new Shape[] { new Box(1, 1, 9, 9, "red") }, shapes);
    }

    [Fact]
    public void Every_problem_is_one_plain_line_without_long_dashes()
    {
        string[] problems =
        {
            Bad("{}"),
            Bad("""{"shapes":[]}"""),
            Bad(Many(21)),
            Bad(One("5")),
            Bad(One("""{"kind":"circle"}""")),
            Bad(One("""{"kind":"box","region":[1,1,2,2],"color":"pink"}""")),
            Bad(One("""{"kind":"arrow","from":[1,1]}""")),
            Bad(One("""{"kind":"arrow","from":[1,1],"to":[5000,5]}""")),
            Bad(One("""{"kind":"arrow","from":[1,1],"to":[1,1]}""")),
            Bad(One("""{"kind":"box"}""")),
            Bad(One("""{"kind":"box","region":[5,5,5,9]}""")),
            Bad(One("""{"kind":"note","text":"x"}""")),
            Bad(One("""{"kind":"note","at":[5,5]}""")),
        };
        Assert.All(problems, problem =>
        {
            Assert.DoesNotContain('\n', problem);
            Assert.DoesNotContain('\u2013', problem);
            Assert.DoesNotContain('\u2014', problem);
            Assert.EndsWith(".", problem);
        });
        Assert.Equal(problems.Length, problems.Distinct().Count());
    }

    [Fact]
    public void A_very_long_wrong_value_is_cut_short_in_the_problem()
    {
        string problem = Bad(One($$"""{"kind":"{{new string('z', 5000)}}"}"""));
        Assert.True(problem.Length < 300, $"The problem is {problem.Length} characters long.");
    }

    // ---- what the brain is told about the tool

    private static readonly string[] Plain = { "type", "properties", "items", "enum", "required", "description", "additionalProperties", "anyOf" };

    [Fact]
    public void The_tool_schema_names_exactly_the_kinds_and_colors_the_reader_takes()
    {
        using var schema = JsonDocument.Parse(Shapes.ToolInputSchema);
        var kinds = new SortedSet<string>();
        var colors = new SortedSet<string>();
        Walk(schema.RootElement, (name, value) =>
        {
            if (name != "properties") return;
            if (value.TryGetProperty("kind", out JsonElement kind))
                foreach (JsonElement k in kind.GetProperty("enum").EnumerateArray()) kinds.Add(k.GetString()!);
            if (value.TryGetProperty("color", out JsonElement color))
                foreach (JsonElement c in color.GetProperty("enum").EnumerateArray()) colors.Add(c.GetString()!);
        });

        Assert.Equal(new[] { "arrow", "box", "note" }, kinds);
        Assert.Equal(new[] { "blue", "green", "red", "white", "yellow" }, colors);
        Assert.Equal(kinds, new SortedSet<string>(Shapes.Kinds));
        Assert.Equal(colors, new SortedSet<string>(Shapes.Colors));
    }

    [Fact]
    public void The_tool_schema_keeps_to_the_plain_words_every_mode_of_the_brain_takes()
    {
        using var schema = JsonDocument.Parse(Shapes.ToolInputSchema);
        JsonElement root = schema.RootElement;
        Assert.Equal("object", root.GetProperty("type").GetString());
        Assert.Equal("array", root.GetProperty("properties").GetProperty("shapes").GetProperty("type").GetString());
        Assert.Equal(new[] { "shapes" }, root.GetProperty("required").EnumerateArray().Select(r => r.GetString()));

        int objects = 0;
        WalkSchemas(root, node =>
        {
            foreach (JsonProperty word in node.EnumerateObject()) Assert.Contains(word.Name, Plain);
            if (node.TryGetProperty("type", out JsonElement type) && type.GetString() == "object")
            {
                objects++;
                Assert.Equal(JsonValueKind.False, node.GetProperty("additionalProperties").ValueKind);
                // Every required part must be a declared one.
                foreach (JsonElement required in node.GetProperty("required").EnumerateArray())
                    Assert.True(node.GetProperty("properties").TryGetProperty(required.GetString()!, out _), required.GetString());
            }
        });
        Assert.Equal(4, objects);
    }

    [Fact]
    public void An_example_built_from_the_schema_is_taken_by_the_reader()
    {
        // One shape of each kind with exactly the parts the schema asks for, and each color once.
        using var schema = JsonDocument.Parse(Shapes.ToolInputSchema);
        JsonElement items = schema.RootElement.GetProperty("properties").GetProperty("shapes").GetProperty("items");
        var built = new List<string>();
        foreach (JsonElement kind in items.GetProperty("anyOf").EnumerateArray())
        {
            var parts = new List<string>();
            foreach (JsonElement required in kind.GetProperty("required").EnumerateArray())
            {
                string name = required.GetString()!;
                JsonElement part = kind.GetProperty("properties").GetProperty(name);
                parts.Add($"\"{name}\":" + name switch
                {
                    "kind" => $"\"{part.GetProperty("enum")[0].GetString()}\"",
                    "from" => "[10,10]",
                    "to" => "[50,60]",
                    "at" => "[10,10]",
                    "region" => "[10,10,50,60]",
                    "text" => "\"Click here\"",
                    _ => throw new InvalidOperationException($"The schema asks for a part this test does not know: {name}"),
                });
            }
            built.Add("{" + string.Join(",", parts) + "}");
        }

        Assert.Equal(3, Good("{\"shapes\":[" + string.Join(",", built) + "]}").Count);
    }

    [Fact]
    public void The_tool_description_tells_the_brain_what_it_must_know()
    {
        string text = Shapes.ToolDescription;
        Assert.Contains("show", text);
        Assert.Contains("replaces", text);
        Assert.Contains("screen picture", text);
        Assert.DoesNotContain('\u2013', text);
        Assert.DoesNotContain('\u2014', text);
        Assert.DoesNotContain('\u2013', Shapes.ToolInputSchema);
        Assert.DoesNotContain('\u2014', Shapes.ToolInputSchema);
    }

    /// <summary>Calls back for every named value anywhere in the JSON.</summary>
    private static void Walk(JsonElement node, Action<string, JsonElement> seen)
    {
        if (node.ValueKind == JsonValueKind.Object)
            foreach (JsonProperty property in node.EnumerateObject())
            {
                seen(property.Name, property.Value);
                Walk(property.Value, seen);
            }
        else if (node.ValueKind == JsonValueKind.Array)
            foreach (JsonElement item in node.EnumerateArray()) Walk(item, seen);
    }

    /// <summary>Calls back for the schema itself and every schema nested in it, but not for the lists of names in between.</summary>
    private static void WalkSchemas(JsonElement schema, Action<JsonElement> seen)
    {
        seen(schema);
        if (schema.TryGetProperty("properties", out JsonElement properties))
            foreach (JsonProperty property in properties.EnumerateObject()) WalkSchemas(property.Value, seen);
        if (schema.TryGetProperty("items", out JsonElement items)) WalkSchemas(items, seen);
        if (schema.TryGetProperty("anyOf", out JsonElement any))
            foreach (JsonElement one in any.EnumerateArray()) WalkSchemas(one, seen);
    }
}
