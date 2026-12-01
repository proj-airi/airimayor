using System;
using CS2MCP;
using Game.Prefabs;
using Unity.Mathematics;
using Xunit;

namespace airimayor.Tests
{
    public class OsmRoadUpgradeTests
    {
        [Fact]
        public void Reading_a_road_exports_its_actual_standard_features()
        {
            var upgrades = new CompositionFlags(default, CompositionFlags.Side.SecondaryBeautification,
                CompositionFlags.Side.ParkingSpaces | CompositionFlags.Side.WideSidewalk);
            var road = new CityOsmRoadSource
            {
                Index = 14, Entity = "14:3", Prefab = "Small Road", Highway = "residential",
                Start = new CityOsmJunction { Index = 1, Entity = "1:2", Position = float3.zero },
                End = new CityOsmJunction { Index = 2, Entity = "2:2", Position = new float3(50, 0, 0) },
                Curve = RoadPath.Straight(float3.zero, new float3(50, 0, 0)),
                UpgradeTags = OsmRoadUpgrades.Export(upgrades, Measure(upgrades, baseLighting: true))
            };
            var district = CityOsm.Export(new[] { road }, Array.Empty<CityOsmBuildingSource>());
            var tags = OsmDocument.Read(district.Write()).Ways[15].Tags;

            Assert.Equal("yes", tags["lit"]);
            Assert.Equal("yes", tags["tree_lined:left"]);
            Assert.Equal("yes", tags["parking:right"]);
            Assert.Equal("no", tags["parking:left"]);
            Assert.Equal("4", tags["sidewalk:right:width"]);
        }

        [Fact]
        public void Editing_one_side_and_removing_lighting_preserves_other_native_features()
        {
            var previous = new CompositionFlags(CompositionFlags.General.Lighting, CompositionFlags.Side.PrimaryTrack,
                CompositionFlags.Side.ParkingSpaces);
            var way = new OsmWay(12);
            way.Tags["tree_lined:left"] = "yes";
            way.Tags["lit"] = "no";
            way.Tags["verge:left:surface"] = "grass";

            var plan = OsmRoadUpgrades.Resolve(way, previous, false, flags => Measure(flags));

            Assert.Equal(CompositionFlags.Side.PrimaryTrack | CompositionFlags.Side.SecondaryBeautification
                | CompositionFlags.Side.PrimaryBeautification, plan.Flags.m_Left);
            Assert.Equal(previous.m_Right, plan.Flags.m_Right);
            Assert.Equal(default, plan.Flags.m_General);
            Assert.Null(plan.Features.Mismatch(Measure(plan.Flags)));
        }

        [Fact]
        public void Already_installed_lighting_does_not_add_a_game_upgrade()
        {
            var way = new OsmWay(12);
            way.Tags["lit"] = "yes";

            var plan = OsmRoadUpgrades.Resolve(way, default, false, flags => Measure(flags, baseLighting: true));

            Assert.Equal(default, plan.Flags.m_General);
            Assert.Equal(default, plan.Flags.m_Left);
            Assert.Equal(default, plan.Flags.m_Right);
        }

        [Fact]
        public void A_light_integrated_into_the_road_asset_cannot_be_removed_as_an_upgrade()
        {
            var way = new OsmWay(12);
            way.Tags["lit"] = "no";

            var error = Assert.Throws<FormatException>(() =>
                OsmRoadUpgrades.Resolve(way, default, false, flags => Measure(flags, baseLighting: true)));

            Assert.Contains("cannot realize lit", error.Message);
        }

        [Fact]
        public void Changing_sides_through_a_reversed_prefab_matches_the_written_direction()
        {
            var previous = new CompositionFlags(default, CompositionFlags.Side.ParkingSpaces, default);
            var way = new OsmWay(12);
            way.Tags["sidewalk:left:width"] = "4 m";
            way.Tags["parking:right"] = "no";

            var plan = OsmRoadUpgrades.Resolve(way, previous, true, flags => Measure(flags));

            Assert.Equal(default, plan.Flags.m_Left);
            Assert.Equal(CompositionFlags.Side.WideSidewalk, plan.Flags.m_Right);
            Assert.Null(plan.Features.Mismatch(Measure(plan.Flags)));
        }

        [Fact]
        public void A_width_between_the_available_native_sidewalk_variants_is_rejected()
        {
            var way = new OsmWay(12);
            way.Tags["sidewalk:left:width"] = "3";

            var error = Assert.Throws<FormatException>(() =>
                OsmRoadUpgrades.Resolve(way, default, false, flags => Measure(flags)));

            Assert.Contains("sidewalk:left:width", error.Message);
        }

        [Theory]
        [InlineData("verge", "surface", "grass")]
        [InlineData("sidewalk", "width", "2")]
        public void Removing_a_roadside_feature_requires_removing_its_inconsistent_attributes(string feature, string attribute, string value)
        {
            var way = new OsmWay(12);
            way.Tags[feature + ":right"] = "no";
            way.Tags[feature + ":right:" + attribute] = value;

            var error = Assert.Throws<FormatException>(() =>
                OsmRoadUpgrades.Resolve(way, default, false, flags => Measure(flags)));

            Assert.Contains("Remove the " + feature + " " + attribute, error.Message);
        }

        private static OsmRoadFeatures Measure(CompositionFlags flags, bool baseLighting = false) =>
            new OsmRoadFeatures(baseLighting || (flags.m_General & CompositionFlags.General.Lighting) != 0,
                MeasureSide(flags.m_Left), MeasureSide(flags.m_Right));

        private static OsmRoadSideFeatures MeasureSide(CompositionFlags.Side flags) => new OsmRoadSideFeatures(
            (flags & CompositionFlags.Side.ParkingSpaces) != 0,
            (flags & CompositionFlags.Side.SecondaryBeautification) != 0,
            (flags & CompositionFlags.Side.PrimaryBeautification) != 0, sidewalk: true,
            (flags & CompositionFlags.Side.WideSidewalk) != 0 ? 4f : 2f);
    }
}
