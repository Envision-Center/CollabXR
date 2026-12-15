using System.Collections.Generic;
using UnityEngine;

namespace CollabXR
{
    public class TrackablePreview : MonoBehaviour
    {
		public List<Pose> sampledPoses;
		public void Sample(Pose p, Rect size)
		{
			sampledPoses.Add(p);
			transform.localScale = new Vector3(size.x, size.y, 1);
		}
    }
}
