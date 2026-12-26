Attribute VB_Name = "modCopyDocs"
Option Explicit
'------------------ копипрование файлов из папок с документами в папку рядом с актом ------------------
Sub CopyAndRenameFiles(pefix As String, arr As Variant, newFolderName As String, номер_по_порядку As Integer)
    Dim fso         As Object
    Set fso = CreateObject("Scripting.FileSystemObject")

    Dim sourceFolderPath As String
    Dim destFolderPath As String
    Dim file        As Object
    Dim folder      As Object
    Dim i As Integer, fileIndex As Integer
    
    On Error Resume Next

    ' Перебор каждого элемента массива
    For i = LBound(arr) To UBound(arr)
        ' Путь к исходной папке
        sourceFolderPath = fso.BuildPath(fso.GetParentFolderName(ThisWorkbook.fullName) & "\" & pefix, arr(i))

        ' Проверка существования исходной папки
        If fso.FolderExists(sourceFolderPath) Then
            Set folder = fso.GetFolder(sourceFolderPath)
            fileIndex = 1

            ' Перебор всех файлов в текущей папке
            For Each file In folder.Files
                ' Формирование нового имени файла
                Dim newFileName As String
                newFileName = Format(номер_по_порядку, "000") & "_" & arr(i) & "_" & fileIndex & "_" & file.Name

                ' Копирование и переименование файла
                file.Copy fso.BuildPath(newFolderName, newFileName)

                fileIndex = fileIndex + 1
            Next file
        End If
    Next i
End Sub
