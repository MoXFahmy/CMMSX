namespace FourC.Cmms.Core.Maps;

/// <summary>0.42.0: how a saved position got there. Stored as a tinyint.</summary>
public enum PositionSource : byte { Typed = 1, Map = 2, Gps = 3, Import = 4 }

/// <summary>
/// 0.42.0: where a map point came from. This is every map tuple's <c>src</c> number and the <c>PointSource</c> stored on a check-in:
/// the job's own spot, its chainage placed on its line, its asset, the asset's parent asset, its location, or its site.
/// </summary>
public enum MapPointSource : byte { Spot = 1, Chainage = 2, Asset = 3, ParentAsset = 4, Location = 5, Site = 6 }
