using CollabXR.VR;
using TMPro;
using UnityEngine;

namespace CollabXR.Colocation
{
    public class CollabSpatialAnchor : MonoBehaviour
    {
		public TextMeshProUGUI display;
		public void Update()
		{
			display.text = $"Drift: {transform.position.magnitude.ToString("F2")}m";
		}
		public void Calibrate()
		{
			HardwareRig.Instance.CalibratePlayspace();
		}
    }
}
