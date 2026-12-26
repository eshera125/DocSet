namespace DocSet.Domain.Library;

public static class MaterialDocumentCompleteness
{
    public static DocumentDateMeaning? DefaultDateMeaning(string kind)
    {
        string normalized = string.Join(' ', MaterialSearch.Normalize(kind).Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (normalized is "сертификат соответствия" || normalized.StartsWith("сертификат соответствия ", StringComparison.Ordinal))
            return DocumentDateMeaning.Issue;
        if (normalized is "декларация о соответствии" || normalized.StartsWith("декларация о соответствии ", StringComparison.Ordinal))
            return DocumentDateMeaning.Registration;
        return null;
    }

    public static string? MissingReason(string kind, string? number, MaterialDocumentDates dates)
    {
        if (DefaultDateMeaning(kind) is null) return null;
        bool hasDocumentDate = dates.DocumentDate is { State: DocumentDateState.Recorded, Value: not null,
            Meaning: DocumentDateMeaning.Registration or DocumentDateMeaning.Issue };
        bool hasStart = dates.ValidFrom is { State: DocumentDateState.Recorded, Value: not null,
            Meaning: DocumentDateMeaning.ValidFrom };
        const string missingStart = "дата регистрации, выдачи или начала действия";
        var end = dates.ValidUntil;
        var missing = new List<string>(3);
        var review = new List<string>(3);
        if (number is null || !number.Any(char.IsDigit))
            missing.Add("регистрационный номер");
        if (!hasDocumentDate && !hasStart)
            missing.Add(missingStart);
        if (hasDocumentDate && dates.DocumentDate!.NeedsReview)
            review.Add("дата регистрации или выдачи");
        if (hasStart && dates.ValidFrom!.NeedsReview)
            review.Add("дата начала действия");
        if (end is not ({ State: DocumentDateState.Recorded, Value: not null } or
            { State: DocumentDateState.NotApplicable or DocumentDateState.Indefinite }))
            missing.Add("дата окончания действия");
        else if (end.NeedsReview)
            review.Add("дата окончания действия");
        string? incomplete = missing.Count switch
        {
            0 => null,
            1 when missing[0] == "дата окончания действия" => "Не заполнена дата окончания действия.",
            1 when missing[0] == missingStart => $"Не заполнена {missingStart}.",
            1 => "Не заполнен регистрационный номер.",
            _ => $"Не заполнены: {string.Join(", ", missing)}."
        };
        if (review.Count == 0) return incomplete;
        string verification = $"Требуется сверка реквизитов ({string.Join(", ", review)}).";
        return incomplete is null ? verification : incomplete + " " + verification;
    }
}
