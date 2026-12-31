using System;
using System.ComponentModel;
using InkCanvas.ReleaseManager.Localization;
using InkCanvas.ReleaseManager.Models;

namespace InkCanvas.ReleaseManager.ViewModels
{
    internal sealed class PolicyFileItemViewModel : ObservableObject
    {
        private PolicyEditorViewModel _editor;
        private bool _isSelected;

        internal PolicyFileItemViewModel(
            PolicyFileDescriptor descriptor,
            PolicyEditorViewModel editor)
        {
            Descriptor = descriptor;
            AttachEditor(editor);
        }

        public PolicyFileDescriptor Descriptor { get; }
        public string Title => Descriptor.Channel + " / " + Descriptor.Track;
        public string FileName => Descriptor.Path;
        public PolicyEditorViewModel Editor => _editor;

        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }

        public bool IsDirty => Editor?.IsDirty ?? false;
        public bool IsValid => Editor?.IsValid ?? false;
        public bool Exists => Editor?.Exists ?? false;
        public bool IsReadOnly => Editor != null && !Editor.CanEdit;

        public string StateLabel
        {
            get
            {
                if (Editor == null)
                    return Loc.Get("Policy_MissingShort");
                if (Editor.IsDirty)
                    return Loc.Get("Policy_UnsavedShort");
                if (!Descriptor.IsSupported)
                    return Loc.Get("Policy_ReadOnlyShort");
                if (!Editor.Exists)
                    return Loc.Get("Policy_MissingShort");
                return Editor.IsValid
                    ? Loc.Get("Policy_SyncedShort")
                    : Loc.Get("Policy_InvalidShort");
            }
        }

        public string StateTone
        {
            get
            {
                if (Editor == null)
                    return "danger";
                if (Editor.IsDirty)
                    return "warning";
                if (!Descriptor.IsSupported)
                    return "neutral2";
                if (!Editor.Exists || !Editor.IsValid)
                    return "danger";
                return "success";
            }
        }

        public string SupportNote => Loc.Get(Descriptor.SupportNoteKey);

        private void AttachEditor(PolicyEditorViewModel editor)
        {
            if (_editor != null)
                _editor.PropertyChanged -= Editor_PropertyChanged;
            _editor = editor;
            if (_editor != null)
                _editor.PropertyChanged += Editor_PropertyChanged;
            RefreshState();
        }

        private void Editor_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(PolicyEditorViewModel.IsDirty) ||
                e.PropertyName == nameof(PolicyEditorViewModel.IsValid) ||
                e.PropertyName == nameof(PolicyEditorViewModel.LoadError) ||
                e.PropertyName == nameof(PolicyEditorViewModel.RemoteSha))
            {
                RefreshState();
            }
        }

        private void RefreshState()
        {
            OnPropertyChanged(nameof(IsDirty));
            OnPropertyChanged(nameof(IsValid));
            OnPropertyChanged(nameof(Exists));
            OnPropertyChanged(nameof(IsReadOnly));
            OnPropertyChanged(nameof(StateLabel));
            OnPropertyChanged(nameof(StateTone));
            OnPropertyChanged(nameof(SupportNote));
        }
    }
}
