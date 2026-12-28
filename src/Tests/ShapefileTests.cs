public class ShapefileTests
{
    [Test]
    public async Task Point_shapefile()
    {
        var source = new FeatureCollection
        {
            new Feature(new Point(1, 2)),
            new Feature(new Point(3, 4))
        };
        var back = TestSupport.RoundtripShapefile(source);
        await Assert.That(back.Features[1].Geometry).IsTypeOf<Point>();
    }

    [Test]
    public async Task MultiPoint_shapefile()
    {
        var source = new FeatureCollection
        {
            new Feature(new MultiPoint([new(1, 2), new(3, 4)]))
        };
        var back = TestSupport.RoundtripShapefile(source);
        await Assert.That(back.Features[0].Geometry).IsTypeOf<MultiPoint>();
    }

    [Test]
    public async Task Polyline_shapefile()
    {
        var source = new FeatureCollection
        {
            new Feature(new LineString([new(0, 0), new(1, 1)])),
            new Feature(new MultiLineString([new([new(2, 2), new(3, 3)]), new([new(4, 4), new(5, 5)])])),
        };
        var back = TestSupport.RoundtripShapefile(source);
        await Assert.That(back.Features[0].Geometry).IsTypeOf<LineString>();
        await Assert.That(back.Features[1].Geometry).IsTypeOf<MultiLineString>();
    }

    [Test]
    public async Task Reads_without_dbf()
    {
        using var directory = new TempDirectory();
        var path = Path.Combine(directory, "d.shp");
        Shapefile.Write(path, [new Feature(new Point(1, 2))]);
        File.Delete(Path.ChangeExtension(path, ".dbf"));
        var back = Shapefile.Read(path);
        await Assert.That(back.Features[0].Properties.Count).IsEqualTo(0);
    }

    [Test]
    public async Task Attribute_types_round_trip()
    {
        var a = new Feature(new Point(0, 0))
        {
            Properties =
            {
                ["flag"] = true,
                ["count"] = 3L,
                ["ratio"] = 2.5d,
                ["label"] = "x"
            }
        };

        var b = new Feature(new Point(1, 1))
        {
            Properties =
            {
                ["flag"] = false,
                ["count"] = null,
                ["ratio"] = null,
                ["label"] = null
            }
        };

        // no flag => logical '?'
        var c = new Feature(new Point(2, 2));

        var back = TestSupport.RoundtripShapefile([a, b, c]);

        await Assert.That((bool)back.Features[0].Properties["flag"]!).IsTrue();
        await Assert.That(back.Features[0].Properties["count"]).IsEqualTo(3L);
        await Assert.That(back.Features[0].Properties["ratio"]).IsEqualTo(2.5d);
        await Assert.That(back.Features[0].Properties["label"]).IsEqualTo("x");
        await Assert.That((bool)back.Features[1].Properties["flag"]!).IsFalse();
        await Assert.That(back.Features[1].Properties["count"]).IsNull();
        await Assert.That(back.Features[2].Properties["flag"]).IsNull();
    }

    [Test]
    public async Task Large_long_attribute_round_trips_without_truncation()
    {
        // A DBF numeric field's width was capped at 18, so any long >= 10^18 lost its
        // least-significant digits on write — FitNumeric copies only the leading Length chars, so a
        // 19-digit value came back short by a factor of ten. The integer field now widens to 20 (the
        // most a 64-bit integer ever needs: long.MinValue is "-9223372036854775808"), so these
        // 19- and 20-character values round-trip exactly.
        var source = new FeatureCollection
        {
            new Feature(new Point(0, 0))
            {
                Properties =
                {
                    ["big"] = 1_234_567_890_123_456_789L // 19 digits, above 10^18
                }
            },
            new Feature(new Point(1, 1))
            {
                Properties =
                {
                    ["big"] = long.MinValue // "-9223372036854775808", 20 chars — the widest case
                }
            }
        };

        var back = TestSupport.RoundtripShapefile(source);

        await Assert.That(back.Features[0].Properties["big"]).IsEqualTo(1_234_567_890_123_456_789L);
        await Assert.That(back.Features[1].Properties["big"]).IsEqualTo(long.MinValue);
    }

    [Test]
    public async Task Null_and_empty_geometry()
    {
        var source = new FeatureCollection
        {
            new Feature(new Point(1, 2)), new Feature()
        };
        var back = TestSupport.RoundtripShapefile(source);
        await Assert.That(back.Features[1].Geometry).IsNull();
    }

    [Test]
    public async Task All_null_geometry_collection()
    {
        var source = new FeatureCollection
        {
            new Feature(), new Feature()
        };
        var back = TestSupport.RoundtripShapefile(source);
        await Assert.That(back.Count).IsEqualTo(2);
        await Assert.That(back.Features[0].Geometry).IsNull();
    }

    [Test]
    public async Task Mixed_geometry_categories_throw()
    {
        var source = new FeatureCollection
        {
            new Feature(new Point(0, 0)),
            new Feature(new LineString([new(0, 0), new(1, 1)])),
        };
        await Assert.That(TestSupport.ThrowsGeo(() => TestSupport.RoundtripShapefile(source))).IsTrue();
    }

    // A layer name comes from the source file (a KML <name>, a TopoJSON object key, a KMZ entry), so a
    // crafted one must not steer a directory write out of the directory. "../bundle-sibling" shares the
    // target's prefix, which a containment check that ignores the trailing separator would let through.
    [Test]
    [Arguments("../escaped")]
    [Arguments("nested/../../escaped")]
    [Arguments("../bundle-sibling")]
    public async Task Directory_write_rejects_layer_name_that_escapes(string name)
    {
        using var directory = new TempDirectory();
        await AssertDirectoryWriteRejected(directory, NamedLayer(name));
    }

    [Test]
    public async Task Directory_write_rejects_rooted_layer_name()
    {
        using var directory = new TempDirectory();
        await AssertDirectoryWriteRejected(directory, NamedLayer(Path.Combine(directory, "escaped")));
    }

    [Test]
    public async Task Directory_write_rejects_escaping_name_read_from_kmz()
    {
        using var memory = new MemoryStream();
        await using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var name in new[] {"../escaped", "other"})
            {
                await using var entry = await archive.CreateEntry($"{Path.GetFileName(name)}.kml").OpenAsync();
                entry.Write(Encoding.UTF8.GetBytes(
                    $"""<kml xmlns="http://www.opengis.net/kml/2.2"><Document><name>{name}</name><Placemark><Point><coordinates>1,2</coordinates></Point></Placemark></Document></kml>"""));
            }
        }

        memory.Position = 0;
        using var directory = new TempDirectory();
        await AssertDirectoryWriteRejected(directory, Kmz.Read(memory));
    }

    static FeatureCollection NamedLayer(string name)
    {
        var root = new FeatureCollection();
        root.Children.Add(
            new()
            {
                Name = name,
                Features =
                {
                    new Feature(new Point(1, 2))
                }
            });
        return root;
    }

    static async Task AssertDirectoryWriteRejected(string directory, FeatureCollection collection)
    {
        var bundle = Path.Combine(directory, "bundle");
        Directory.CreateDirectory(bundle);

        await Assert.That(TestSupport.ThrowsGeo(() => Shapefile.Write(bundle, collection))).IsTrue();
        await Assert.That(Directory.GetFiles(directory, "*", SearchOption.AllDirectories)).IsEmpty();
    }
}
