using Robust.Shared.GameStates;
using Robust.Shared.Serialization.Manager.Attributes;

namespace Content.Shared.Buckle.Components;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class CargoStrapBuckleComponent : Component
{
    [DataField, AutoNetworkedField]
    public string JointId = string.Empty;
}
