using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Enables and disables configured InputActionAssets on lifecycle events
/// without depending on XR Interaction Toolkit's InputActionManager.
/// </summary>
public class VRInputActivator : MonoBehaviour
{
    [SerializeField] private InputActionAsset[] actionAssets;

    private void OnEnable()
    {
        SetAssetsEnabled(true);
    }

    private void OnDisable()
    {
        SetAssetsEnabled(false);
    }

    private void SetAssetsEnabled(bool enabledState)
    {
        if (actionAssets == null)
            return;

        for (int i = 0; i < actionAssets.Length; i++)
        {
            InputActionAsset asset = actionAssets[i];
            if (asset == null)
                continue;

            if (enabledState)
                asset.Enable();
            else
                asset.Disable();
        }
    }
}
