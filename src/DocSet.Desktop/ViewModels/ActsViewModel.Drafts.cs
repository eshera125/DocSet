using System.IO;
using DocSet.Application.Grid;
using DocSet.Application.Objects;

namespace DocSet.Desktop.ViewModels;

public sealed partial class ActsViewModel
{
    private string _draftStatus = "";
    public string DraftStatus { get => _draftStatus; private set => SetField(ref _draftStatus, value); }

    internal Func<DraftInput?>? CaptureActiveInput { get; set; }
    internal Func<DraftInput?>? CaptureCardInput { get; set; }
    internal Func<IEnumerable<string>>? ValidateDraftCard { get; set; }
    internal Action? CommitForSave { get; set; }

    internal DraftInput? IdentifyDraftInput(IGridRow row, string field, string text)
    {
        if (string.IsNullOrEmpty(field)) return null;
        foreach (var candidate in DraftRows().Where(candidate => ReferenceEquals(candidate.Row, row)))
            if (candidate.Columns.All.Any(column => column.Key == field && column.IsEditable) && row.GetCellText(field) != text)
                return new(candidate.Section, candidate.Id, field, text, IsActive: true);
        return null;
    }

    internal bool HasWorkingDraftChanges => HasUnsavedChanges || CaptureActiveInput?.Invoke() is not null ||
        CaptureCardInput?.Invoke() is not null;

    internal sealed record VerifiedDraftWriteResult(
        bool IsVerified,
        DraftEntry? Entry = null,
        WorkingDraft? Draft = null,
        string? Error = null);

    internal DraftContent? CaptureDraftContent(bool onlyWhenChanged = false)
    {
        if (_session is not { } session || _data is not { } data) return null;
        var inputs = new Dictionary<(string, Guid, string), DraftInput>();
        void Add(DraftInput? input)
        {
            if (input is not null) inputs[(input.Section, input.RowId, input.Field)] = input;
        }
        Add(CaptureCardInput?.Invoke());
        Add(CaptureActiveInput?.Invoke());
        if (onlyWhenChanged && !HasUnsavedChanges && inputs.Count == 0) return null;
        foreach (var row in DraftRows().Where(row => row.Row.HasErrors))
            foreach (var column in row.Columns.All.Where(column => column.IsEditable))
            {
                var key = (row.Section, row.Id, column.Key);
                if (!inputs.ContainsKey(key) && row.Row.GetInputError(column.Key) is not null)
                    Add(new(row.Section, row.Id, column.Key, row.Row.GetCellText(column.Key)));
            }
        return new DraftContent(CatalogState.From(session.Catalog), CurrentActs.ToArray(),
            data.CollectLibraryChanges(), data.ObjectMaterialVersionEdits, session.ConstructionDesign?.Documents.ToArray(),
            inputs.Values.OrderBy(value => value.Section, StringComparer.Ordinal).ThenBy(value => value.RowId)
                .ThenBy(value => value.Field, StringComparer.Ordinal).ToArray());
    }

    internal VerifiedDraftWriteResult WriteVerifiedDraft()
    {
        if (_session is not { } session || CaptureDraftContent(onlyWhenChanged: false) is not { } content)
            return new(false, Error: "Черновик недоступен.");
        try
        {
            var saved = session.WriteDraft(content);
            if (saved is null)
            {
                DraftStatus = "Черновик недоступен.";
                return new(false, Error: "Черновик недоступен.");
            }
            var verified = session.VerifyWrittenDraft(saved.Id, saved.Stamp);
            DraftStatus = $"Черновик записан в {saved.WrittenAt.LocalDateTime:HH:mm:ss}";
            return new(true, saved, verified);
        }
        catch (Exception error) when (StorageRecovery.IsRecoveryError(error) || error is InvalidDataException)
        {
            DraftStatus = "Ошибка автосохранения: " + error.Message;
            return new(false, Error: error.Message);
        }
    }

    internal void AutosaveDraft()
    {
        if (_session is not { } session) return;
        try
        {
            if (CaptureDraftContent(onlyWhenChanged: true) is not { } content) return;
            if (session.WriteDraft(content) is { } saved)
                DraftStatus = $"Черновик записан в {saved.WrittenAt.LocalDateTime:HH:mm:ss}";
        }
        catch (Exception error) when (StorageRecovery.IsRecoveryError(error) || error is InvalidDataException)
        {
            DraftStatus = "Ошибка автосохранения: " + error.Message;
        }
    }

    internal bool DiscardWrittenDraft()
    {
        try
        {
            if (_session?.WrittenDraft is { } entry && !_session.RemoveDraft(entry))
                throw new IOException("Черновик изменился. Откройте его список, чтобы проверить версию.");
            DraftStatus = string.Empty;
            return true;
        }
        catch (Exception error) when (StorageRecovery.IsRecoveryError(error))
        {
            RaiseUserError(error.Message);
            return false;
        }
    }

    private void FinishDraftSave(DraftEntry? entry)
    {
        try
        {
            _session!.AcceptDraftSave(entry);
            DraftStatus = string.Empty;
        }
        catch (Exception error) when (StorageRecovery.IsRecoveryError(error))
        {
            DraftStatus = "Объект сохранён. Черновик остался: " + error.Message;
        }
    }

    private void RestoreDraftInputs(DraftContent draft)
    {
        var rows = Editor.Rows.ToDictionary(row => row.ActId);
        foreach (var input in draft.Inputs.Where(input => input.Section == "acts"))
            if (rows.TryGetValue(input.RowId, out var row) &&
                row.Act.Status is not (DocSet.Domain.Acts.ActStatus.Signed or DocSet.Domain.Acts.ActStatus.Cancelled) &&
                Editor.Columns.All.Any(column => column.Key == input.Field && column.IsEditable))
                row.TrySetCellText(input.Field, input.Text, out _);
        foreach (var input in draft.Inputs.Where(input => input.Section == "act-details"))
        {
            if (!rows.TryGetValue(input.RowId, out var row)) continue;
            var act = row.Act;
            if (act.Status is DocSet.Domain.Acts.ActStatus.Signed or DocSet.Domain.Acts.ActStatus.Cancelled) continue;
            switch (input.Field)
            {
                case nameof(Application.Acts.ActEditorModel.Level2): act.Level2 = input.Text; break;
                case nameof(Application.Acts.ActEditorModel.Level3): act.Level3 = input.Text; break;
                case nameof(Application.Acts.ActEditorModel.NextWorks): act.NextWorks = input.Text; break;
                case nameof(Application.Acts.ActEditorModel.Copies): act.Copies = input.Text; break;
                case nameof(Application.Acts.ActEditorModel.AdditionalInfo): act.AdditionalInfo = input.Text; break;
                case nameof(Application.Acts.ActEditorModel.ManualAppendices): act.ManualAppendices = input.Text; break;
            }
        }
        foreach (var input in draft.Inputs.Where(input => input.Section == "act-material"))
            if (rows.TryGetValue(input.RowId, out var row) &&
                row.Act.Status is not (DocSet.Domain.Acts.ActStatus.Signed or DocSet.Domain.Acts.ActStatus.Cancelled) &&
                Guid.TryParseExact(input.Field, "N", out Guid materialId) &&
                row.Act.Materials.SingleOrDefault(material => material.ObjectMaterialId == materialId) is { } material)
                material.DisplayNameOverride = input.Text;
        Editor.History.Clear();
        _data!.RestoreDraft(draft);
    }

    private IEnumerable<(string Section, Guid Id, IGridRow Row, GridColumnSet Columns)> DraftRows() =>
        Editor.Rows.Select(row => ("acts", row.ActId, (IGridRow)row, Editor.Columns)).Concat(_data?.DraftRows() ?? []);
}
