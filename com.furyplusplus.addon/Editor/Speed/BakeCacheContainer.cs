using UnityEngine;

namespace FuryPlusPlus {
    /**
     * Root asset that bake-cache copies are attached to as sub-assets, which may be of any type
     * (NDMF's container pattern). Binary serialization is load-bearing: as text YAML a full-avatar
     * snapshot is ~90 MB and parsing it cost ~11 s of every replayed play entry.
     */
    [PreferBinarySerialization]
    internal sealed class BakeCacheContainer : ScriptableObject {
    }
}
