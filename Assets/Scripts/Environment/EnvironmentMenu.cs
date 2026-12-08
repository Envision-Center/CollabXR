using System;
using System.Collections.Generic;
using CollabXR.UI;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Serialization;

namespace CollabXR.Environments
{
	public class EnvironmentMenu : SingletonBehavior<EnvironmentMenu>
	{
		[Header("UI references")]
		[SerializeField]
		private Button pageBackButton;
		[SerializeField]
		private Button pageForwardButton;
		[SerializeField]
		private TMP_Text pageCountText;
		[SerializeField]
		private TMP_Text environmentName;
		[SerializeField]
		private CategoryButtonList categoryButtonList;
		[SerializeField]
		private Transform extensionsParent;
		[SerializeField]
		private ScrollRect teleportScrollRect;
		
		[SerializeField]
		private Button teleportButtonTemplate;
		[SerializeField]
		private Sprite defaultThumbnailSprite;
		
		[SerializeField]
		private Transform objectButtonParent;
		private ObjectButton[] objectButtons;
		
		
		/// <summary>
		/// thumbnail cache, cleared on library refresh
		/// </summary>
		private readonly Dictionary<EnvironmentEntry, Sprite> thumbnails = new();
		/// <summary>
		/// current teleport buttons, cleared on selecting new env in menu
		/// </summary>
		private readonly List<Button> teleportButtons = new();
		private int pageIndex; // paginating envs on page overflow

		///
		/// CURRENT SELECTED ENVIRONMENT
		/// 
		private EnvironmentCategory selectedCategory;
		public EnvironmentEntry selectedEnvironment { get; private set; }
		private int selectedTeleportIndex;

		public Transform ExtensionsParent
		{
			get => extensionsParent;
			set => extensionsParent = value;
		}

		protected override void Awake()
		{
			base.Awake();
			objectButtons = objectButtonParent.GetComponentsInChildren<ObjectButton>();
			for (int i = 0; i < objectButtons.Length; i++)
			{
				int localindex = i;
				objectButtons[i].OnClick.AddListener(() =>
				{
					SelectEnvironmentButton(localindex);
				});
			}
		}

		private void Start()
		{
			EnvironmentManager.Instance.OnEnvironmentLibraryChanged += RefreshLibrary;
			RefreshLibrary();
		}

		protected override void OnDestroy()
		{
			base.OnDestroy();
			EnvironmentManager.Instance.OnEnvironmentLibraryChanged -= RefreshLibrary;
			ClearThumbnails();
		}

		public void Teleport()
		{
			RequestTeleport(selectedEnvironment, selectedTeleportIndex);
		}

		private void RequestTeleport(EnvironmentEntry entry, int teleportIndex)
		{
			if (entry == null || entry != selectedEnvironment || !entry.availableOnThisPlatform ||
				teleportIndex < 0 || teleportIndex >= entry.teleports.Count)
			{
				return;
			}
			selectedTeleportIndex = teleportIndex;
			EnvironmentManager.Instance.RequestRoomEnvironmentChange(entry, teleportIndex);
		}

		/// <summary>
		/// Clears caches and rebuilds the environment library UI
		/// Should not be called during a session (just like all other repository refresh functions in other CollabXR systems)
		/// </summary>
		private void RefreshLibrary()
		{
			Guid previousGuid = selectedEnvironment != null ? selectedEnvironment.assetGUID : Guid.Empty;
			string previousCategory = selectedCategory?.name;
			int previousTeleportIndex = selectedTeleportIndex;
			selectedCategory = null;
			selectedEnvironment = null;

			ClearThumbnails();
			categoryButtonList.ResetCategoryButtons();
			
			IReadOnlyList<EnvironmentCategory> categories = EnvironmentManager.Instance.EnvironmentCategories;
			for (int i = 0; i < categories.Count; i++)
			{
				EnvironmentCategory category = categories[i];
				categoryButtonList.InstantiateCategoryButton(category.name, () => SelectCategory(category));
			}
			SetPage(0);
			categoryButtonList.Select(0);
		}

		private void SelectCategory(EnvironmentCategory category)
		{
			selectedCategory = category;
			SetPage(0);
		}

		/// <summary>
		/// UI Environment grid selection callback, sets the right panel's current selected environment
		/// </summary>
		/// <param name="buttonIndex"></param>
		private void SelectEnvironmentButton(int buttonIndex)
		{
			int index = buttonIndex + pageIndex * objectButtons.Length;
			if (selectedCategory != null && index >= 0 && index < selectedCategory.entries.Count)
			{
				SetSelectedEnvironment(selectedCategory.entries[index]);
			}
		}

		private void SetSelectedEnvironment(EnvironmentEntry entry)
		{
			selectedEnvironment = entry;
			selectedTeleportIndex = 0;
			environmentName.richText = false;

			if (entry == null)
			{
				environmentName.text = "No environments";
			}
			else
			{
				environmentName.text = entry.formattedSceneName + (entry.availableOnThisPlatform ? "" : " (Unavailable)");
			}
			
			RebuildTeleportButtons();
			SetButtons();
		}

		/// <summary>
		/// Clears old TP buttons, creates new tp buttons from the newly selected environment and registers their callbacks.
		/// </summary>
		private void RebuildTeleportButtons()
		{
			foreach (Button button in teleportButtons)
			{
				Destroy(button.gameObject);
			}
			teleportButtons.Clear();
			EnvironmentEntry entry = selectedEnvironment;
			if (entry != null)
			{
				if (entry.teleports.Count == 0)
				{
					CreateTeleportButton("No teleports", false);
				}
				for (int i = 0; i < entry.teleports.Count; i++)
				{
					int teleportIndex = i;
					Button button = CreateTeleportButton(entry.teleports[i], entry.availableOnThisPlatform);
					button.onClick.AddListener(() => RequestTeleport(entry, teleportIndex));
				}
			}
			// set scroll to top
			teleportScrollRect.StopMovement();
			teleportScrollRect.verticalNormalizedPosition = 1;
		}

		private Button CreateTeleportButton(string label, bool interactable)
		{
			Button button = Instantiate(teleportButtonTemplate, teleportScrollRect.content);
			button.name = label;
			TMP_Text text = button.GetComponentInChildren<TMP_Text>(true);
			text.richText = false;
			text.text = label;
			text.enableAutoSizing = true;
			text.fontSizeMin = 12;
			text.fontSizeMax = 16;
			text.overflowMode = TextOverflowModes.Ellipsis;
			button.interactable = interactable;
			button.gameObject.SetActive(true);
			teleportButtons.Add(button);
			return button;
		}

		private Sprite GetThumbnail(EnvironmentEntry entry)
		{
			if (entry.thumbnail == null)
			{
				return defaultThumbnailSprite;
			}
			if (!thumbnails.TryGetValue(entry, out Sprite thumbnail))
			{
				Texture2D texture = entry.thumbnail;
				thumbnail = Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height), new Vector2(0.5f, 0.5f));
				thumbnails.Add(entry, thumbnail);
			}
			return thumbnail;
		}

		private void ClearThumbnails()
		{
			foreach (Sprite thumbnail in thumbnails.Values)
			{
				Destroy(thumbnail);
			}
			thumbnails.Clear();
		}

		/// <summary>
		/// Maps the existing ObjectButton objects to environment entries based on the current category and page index.
		/// Hides ObjectButtons if there are more objectButtons than environments in a category
		/// </summary>
		private void SetButtons()
		{
			for (int i = 0; i < objectButtons.Length; i++)
			{
				int index = i + pageIndex * objectButtons.Length;
				bool exists = selectedCategory != null && index < selectedCategory.entries.Count;
				objectButtons[i].SetShown(exists);
				objectButtons[i].ClearOverlay();
				
				if (!exists)
				{
					objectButtons[i].SetThumbnail(null);
					continue;
				}
				EnvironmentEntry entry = selectedCategory.entries[index];
				objectButtons[i].SetThumbnail(GetThumbnail(entry));
			}
		}

		public void TurnPage(int delta) => SetPage(pageIndex + delta);

		public void SetPage(int index)
		{
			int count = selectedCategory?.entries.Count ?? 0;
			int maxPageIndex = objectButtons.Length > 0 ? Mathf.Max(0, Mathf.CeilToInt(count / (float)objectButtons.Length) - 1) : 0;
			pageIndex = Mathf.Clamp(index, 0, maxPageIndex);
			pageCountText.SetText("Page " + (pageIndex + 1) + "/" + (maxPageIndex + 1));
			pageBackButton.interactable = pageIndex != 0;
			pageForwardButton.interactable = pageIndex != maxPageIndex;
			int firstIndex = pageIndex * objectButtons.Length;
			SetSelectedEnvironment(count > 0 && objectButtons.Length > 0 ? selectedCategory.entries[firstIndex] : null);
		}
	}
}
