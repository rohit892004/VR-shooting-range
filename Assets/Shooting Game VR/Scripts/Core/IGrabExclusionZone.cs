using UnityEngine;

namespace Project.Core
{
    /// <summary>
    /// Marker interface for trigger zones (such as a weapon slide rack) that should
    /// block a second hand from stealing a held grabbable object via primary TryGrab().
    /// </summary>
    public interface IGrabExclusionZone
    {
        Component OwnerGrabbableComponent { get; }
    }
}
