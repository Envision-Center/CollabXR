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
		[FormerlySerializedAs("teleportName")]
		private TMP_Text environmentName;
		[SerializeField]
		private CategoryButtonList categoryButtonList;
		[SerializeField]
		private Transform objectButtonParent;
		[SerializeField]
		private Transform extensionsParent;
		[SerializeField]
		private ScrollRect teleportScrollRect;
		[SerializeField]
		private Button teleportButtonTemplate;
		[SerializeField]
		private Sprite defaultThumbnailSprite;

		private ObjectButton[] objectButtons;
		private EnvironmentCategory selectedCategory;
		private readonly Dictionary<EnvironmentEntry, Sprite> thumbnails = new();
		private readonly List<Button> teleportButtons = new();
		private int pageIndex;
		private int selectedTeleportIndex;

		public EnvironmentEntry selectedEnvironment { get; private set; }

		public string selectedTeleport
		{
			get
			{
				return selectedEnvironment?.teleports != null && selectedTeleportIndex >= 0 &&
					selectedTeleportIndex < selectedEnvironment.teleports.Count
					? selectedEnvironment.teleports[selectedTeleportIndex] : string.Empty;
			}
		}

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
				int captured = i;
				objectButtons[i].OnClick.AddListener(() =>
				{
					SelectEnvironmentButton(captured);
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
			if (EnvironmentManager.Instance != null)
			{
				EnvironmentManager.Instance.OnEnvironmentLibraryChanged -= RefreshLibrary;
			}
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

		private void RefreshLibrary()
		{
			Guid previousGuid = selectedEnvironment?.assetGUID ?? Guid.Empty;
			string previousCategory = selectedCategory?.name;
			int previousTeleportIndex = selectedTeleportIndex;
			ClearThumbnails();
			categoryButtonList.ResetCategoryButtons();
			selectedCategory = null;
			selectedEnvironment = null;

			var categories = EnvironmentManager.Instance.EnvironmentCategories;
			int categoryIndex = 0;
			EnvironmentEntry restoredEntry = null;
			for (int i = 0; i < categories.Count; i++)
			{
				EnvironmentCategory category = categories[i];
				categoryButtonList.InstantiateCategoryButton(category.name, () => SelectCategory(category));
				if (restoredEntry == null && string.Equals(category.name, previousCategory, StringComparison.OrdinalIgnoreCase))
				{
					categoryIndex = i;
				}
				foreach (EnvironmentEntry entry in category.entries)
				{
					if (entry.assetGUID == previousGuid)
					{
						categoryIndex = i;
						restoredEntry = entry;
					}
				}
			}
			if (categories.Count == 0)
			{
				SetPage(0);
				return;
			}

			categoryButtonList.Select(categoryIndex);
			if (restoredEntry != null && objectButtons.Length > 0)
			{
				SetPage(selectedCategory.entries.IndexOf(restoredEntry) / objectButtons.Length);
				SetSelectedEnvironment(restoredEntry);
				selectedTeleportIndex = Mathf.Clamp(previousTeleportIndex, 0, Mathf.Max(0, restoredEntry.teleports.Count - 1));
			}
		}

		private void SelectCategory(EnvironmentCategory category)
		{
			selectedCategory = category;
			SetPage(0);
		}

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
			environmentName.text = entry == null ? "No environments" :
				entry.formattedSceneName + (entry.availableOnThisPlatform ? "" : " (Unavailable)");
			RebuildTeleportButtons();
			SetButtons();
		}

		private void RebuildTeleportButtons()
		{
			foreach (Button button in teleportButtons)
			{
				// Destroy is deferred; hide old destinations immediately.
				button.gameObject.SetActive(false);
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
			LayoutRebuilder.ForceRebuildLayoutImmediate(teleportScrollRect.content);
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
			// Preserve the original sprite's crop for built-in environments.
			if (entry.teleportThumbnails.Count > 0 && entry.teleportThumbnails[0] != null &&
				entry.teleportThumbnails[0].texture == entry.thumbnail)
			{
				return entry.teleportThumbnails[0];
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
				if (entry == selectedEnvironment || !entry.availableOnThisPlatform)
				{
					Color tint = entry == selectedEnvironment
						? new Color(0, 0.7f, 1, 0.3f) : new Color(0.4f, 0.4f, 0.4f, 0.6f);
					objectButtons[i].SetOverlay(true, null, tint);
				}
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
