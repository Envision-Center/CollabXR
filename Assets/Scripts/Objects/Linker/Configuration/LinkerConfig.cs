using System;
using System.Collections.Generic;
using UnityEngine;

namespace CollabXR.Objects.Linker
{
	public class LinkerConfig : SingletonBehavior<LinkerConfig>
	{
		/// <summary>
		/// Number of observers for linker tool connections.
		/// </summary>
		[NonSerialized]
		public EventVariable<int> socketViewers = new();

		[Header("Prefabs")]
		public GameObject prefabConnection;
		public GameObject prefabSocket;
		public GameObject prefabSocketSparksConnection;

		[Header("Display")]
		[Tooltip("Background color to use for socket icons.")]
		public List<Color> colors;

		[Tooltip("Icon to use for data providers.")]
		public List<Texture2D> providerIcon;

		[Tooltip("Icon to use for data consumers.")]
		public List<Texture2D> consumerIcon;

		// Start is called once before the first execution of Update after the MonoBehaviour is created
		void Start() { }
	}
}
