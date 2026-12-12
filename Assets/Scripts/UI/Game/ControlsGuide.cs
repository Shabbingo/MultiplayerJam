using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace Unity.MP_FPS
{
    internal sealed class ControlsGuide : IDisposable
    {
        readonly VisualElement m_Background;
        readonly Button m_OpenButton;
        readonly Button m_BackButton;
        readonly VisualElement m_Overlay;

        public bool IsOpen { get; private set; }

        public ControlsGuide(VisualElement background, Button openButton, bool closeOnEscape = false)
        {
            m_Background = background;
            m_OpenButton = openButton;

            m_Overlay = new VisualElement();
            m_Overlay.AddToClassList("lf-overlay");
            m_Overlay.AddToClassList("lf-hidden");

            var panel = new VisualElement();
            panel.AddToClassList("lf-settings");
            panel.AddToClassList("controls-guide-panel");

            var image = new VisualElement { pickingMode = PickingMode.Ignore };
            image.AddToClassList("controls-guide-image");
            panel.Add(image);

            m_BackButton = new Button(Close) { text = "Back" };
            panel.Add(m_BackButton);
            m_Overlay.Add(panel);
            background.parent.Add(m_Overlay);

            m_OpenButton.clicked += Open;
            if (closeOnEscape)
                m_Overlay.RegisterCallback<KeyDownEvent>(OnKeyDown);
        }

        void Open()
        {
            IsOpen = true;
            m_Background.SetEnabled(false);
            m_Overlay.RemoveFromClassList("lf-hidden");
            m_BackButton.Focus();
        }

        public void Close()
        {
            if (!IsOpen) return;

            IsOpen = false;
            m_Overlay.AddToClassList("lf-hidden");
            m_Background.SetEnabled(true);
            m_OpenButton.Focus();
        }

        void OnKeyDown(KeyDownEvent evt)
        {
            if (evt.keyCode != KeyCode.Escape) return;
            evt.StopPropagation();
            Close();
        }

        public void Dispose()
        {
            Close();
            m_OpenButton.clicked -= Open;
            m_Overlay.RemoveFromHierarchy();
        }
    }
}
