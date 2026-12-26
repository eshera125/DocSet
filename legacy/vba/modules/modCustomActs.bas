Attribute VB_Name = "modCustomActs"
Option Explicit

Sub Ћюбойјкт(id_act As String, номер_по_пор€дку As Integer, row As Range, нова€ѕапка As String, WA As Object)
    Dim WD          As Object      'объект WordDoc
    Dim им€‘айлаЎаблона As String
    Dim путьЎаблона As String
    Dim номерјкта   As String
    Dim название–абот As String
    Dim им€јкта     As String
    Dim fileName    As String
    Dim типјкта     As String
    Dim Dict        As Variant     'словарь
    Dim nReestr     As String      'номер реестра приложений
    Dim приложени€_вручную As String
    Dim pdfFileName As String
    Dim наим_пр_докум As String
    Dim id_act_custom As String
    Dim “аблица_“ипјкта As String



    Set Dict = CreateObject("Scripting.Dictionary")

    With row
        типјкта = .Cells(Range("т_Ѕаза_актов[“ип]").column)
        “аблица_“ипјкта = "допакт_" & типјкта
        им€‘айлаЎаблона = "[шаблоны]\" & типјкта & ".docx"
        путьЎаблона = Replace(ThisWorkbook.fullName, ThisWorkbook.Name, им€‘айлаЎаблона)

        ' ѕроверка существовани€ шаблона
        If ѕроверкаЎаблона(путьЎаблона, типјкта) = False Then
            Exit Sub
        End If

        номерјкта = GetActNumber(row.row)
        id_act_custom = ExtractId(.Cells(Range("т_Ѕаза_актов[Ќаименование работ]").column).value)

        название–абот = Left(.Cells(Range("т_Ѕаза_актов[јвтоназвание работ]").column), 30)
        им€јкта = Format(номер_по_пор€дку, "000") & "_" & Replace_symbols(Replace(типјкта, "_старый", "") & " " & номерјкта)
        fileName = нова€ѕапка & им€јкта & "_" & Replace_symbols(название–абот) & ".docx"

        ''        On Error GoTo errMsg

        FileCopy путьЎаблона, fileName
        Set WD = WA.Documents.Open(fileName)

        ' ѕолучаем ссылку на таблицу "јкт1"
        Dim ws      As Worksheet
        Set ws = ThisWorkbook.Sheets(типјкта)

        'ѕрисваиваем listobject
        Dim lo      As ListObject
        Set lo = ws.ListObjects(“аблица_“ипјкта)

        ' ћассив с именами столбцов
        Dim columns() As String
        Dim headerRange As Range
        Set headerRange = lo.HeaderRowRange

        ' «аполн€ем массив columns именами столбцов
        ReDim columns(1 To headerRange.columns.Count)
        Dim i       As Integer
        For i = 1 To headerRange.columns.Count
            columns(i) = headerRange.Cells(1, i).value
        Next i

        ' ѕроход по столбцам и заполнение словар€
        Dim column  As Variant
        For Each column In columns
            Dim key As String
            Dim value As String

            key = column
            value = Ќайти«начение(id_act_custom, “аблица_“ипјкта & "[id]", “аблица_“ипјкта & "[" & column & "]")

            ' ƒобавл€ем в словарь
            Dict.Add key, value
        Next column


        'Dict.Add "ѕоле1", Ќайти«начение(id_act_custom, “ипјкта & "[id]", “ипјкта & "[ѕоле1]")


        'ѕеребираем все элементы, ранее добавленные в массив.
        '≈сли элемент совпадает с закладкой в акте, то замен€ем закладку значением из массива
        If bShowBar Then Call MyProgresBar(им€јкта)
        Dim k       As Object
        Dim element As Variant
        Set k = WD.bookmarks
        On Error Resume Next
        For Each element In Dict
            If Not k.Item(element) Is Nothing Then
                k.Item(element).Range.Text = Dict.Item(element)
            End If
        Next

        WD.Save
        '         —охран€ем файл Word в формате PDF р€дом с исходным файлом
        If Ќј—“–_—оздать_ѕƒ‘ = "да" Then
            pdfFileName = Left(fileName, InStrRev(fileName, ".") - 1) & ".pdf"
            WD.ExportAsFixedFormat OutputFileName:=pdfFileName, ExportFormat:=17
        End If
        WD.Close False

    End With
    Exit Sub
    ''errMsg:
    ''    If Err.Number = 70 Then    ' ƒоступ к файлу шаблона
    ''        MsgBox "ќткрыт файл шаблона јќ—–.docx. «акройте его и запустите создание актов снова.", vbCritical, "ќшибка доступа к шаблону"
    ''    Else
    ''        MsgBox "ѕроизошла ошибка: " & Err.Description, vbCritical, "ќшибка " & Err.Number
    ''    End If
End Sub

