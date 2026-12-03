using CollabXR.ModExtras.Annotation;
using UnityEngine;

namespace CollabXR.Objects.Linker.Sockets
{
	public class SocketConsumer : SocketBase
	{
		[SerializeField, Tooltip("What kind of data type this socket consumes. Determines visual.")]
		protected SocketBehavior dataType;

		protected override void Awake()
		{
			flow = SocketFlowDirection.Consumer;
			base.Awake();
		}

		protected override Color GetSocketColor()
		{
			return LinkerConfig.Instance.colors[(int)dataType];
		}

		protected override Texture2D GetSocketIcon()
		{
			return LinkerConfig.Instance.consumerIcon[(int)dataType];
		}
	}
}
