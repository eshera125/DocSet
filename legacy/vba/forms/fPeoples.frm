VERSION 5.00
Begin {C62A69F0-16DC-11CE-9E98-00AA00574A4F} fPeoples 
   Caption         =   "Выбор сотрудника"
   ClientHeight    =   7860
   ClientLeft      =   49
   ClientTop       =   420
   ClientWidth     =   13083
   OleObjectBlob   =   "fPeoples.frx":0000
   StartUpPosition =   1  'CenterOwner
End
Attribute VB_Name = "fPeoples"
Attribute VB_GlobalNameSpace = False
Attribute VB_Creatable = False
Attribute VB_PredeclaredId = True
Attribute VB_Exposed = False

Option Explicit
Dim arr             As Variant
Private Sub CommandButton1_Click()
    Unload Me
    ActiveCell.Offset(0, 1).Select
End Sub

Private Sub CommandButton2_Click()
    Dim nRow As Long, nCol As Long
    Dim User        As String
    Dim indexVal As Long
    

    indexVal = ListBox1.ListIndex
    If indexVal = -1 Then
        Call MsgBox("Выберите представителя.", vbExclamation, "Ничего не выбрано")
        Exit Sub
    End If



    nRow = ActiveCell.row
    nCol = ActiveCell.column
    'ActiveCell = Me.ListBox1.Value & Me.ListBox1.List(Me.ListBox1.ListIndex, 2)
    User = "[" & Me.ListBox1.value & "]_" & Me.ListBox1.List(Me.ListBox1.ListIndex, 2)
    ActiveCell = User
    CommandButton1_Click
End Sub

Private Sub ListBox1_DblClick(ByVal Cancel As MSForms.ReturnBoolean)
    CommandButton2_Click
End Sub

Private Sub TextBox1_Change()
    ListBox1.Clear
    Dim r           As Long
    Dim c           As Long
    Dim iCount      As Long
    Dim jCount      As Long
    iCount = UBound(arr)
    jCount = UBound(arr, 2)
    For r = 1 To iCount
        For c = 1 To jCount
            If arr(r, c) = "" Then Exit For
            'ListBox1.AddItem Arr(r, c)
            If InStr(1, arr(r, c), TextBox1.Text, vbTextCompare) > 0 Then ListBox1.AddItem arr(r, c)
        Next c
    Next r
End Sub
Private Sub UserForm_Initialize()

    'Arr = Лист2.UsedRange

    arr = Range("т_Люди").value
    ListBox1.List = arr
    Dim Тип         As String
    Тип = Replace(Cells(2, ActiveCell.column).value, " 1", "")
    Тип = Replace(Тип, " 2", "")
    Тип = Replace(Тип, " 3", "")
    Me.Caption = "Выбор представителя — " & Тип
    '    'Столбец_даты = Range("т_База_актов[Дата акта]").Column
    Dim датаАкта    As Date
    датаАкта = Cells(ActiveCell.row, Range("т_База_актов[Дата акта]").column).value
    Dim i           As Long
    Dim iCount      As Long
    iCount = Me.ListBox1.ListCount - 1
    For i = iCount To 0 Step -1
        If Me.ListBox1.List(i, 1) <> Тип Then
            Me.ListBox1.RemoveItem (i)

        End If
    Next i

    For i = Me.ListBox1.ListCount - 1 To 0 Step -1
        '    MsgBox "из списка " & Me.ListBox1.List(i, 7)
        '    MsgBox "из таблицы " & Cells(ActiveCell.row, Столбец_даты).Value
        If Me.ListBox1.List(i, 8) = "" Then
            If Me.ListBox1.List(i, 7) > датаАкта Then
                Me.ListBox1.RemoveItem (i)
            End If
        Else
            If Me.ListBox1.List(i, 7) > датаАкта Or Me.ListBox1.List(i, 8) < датаАкта Then
                Me.ListBox1.RemoveItem (i)
            End If
        End If
    Next i

    With Me.ListBox1
        For i = 0 To .ListCount - 1
            .List(i, 7) = Format(.List(i, 7), "DD.MM.YYYY")
            .List(i, 8) = Format(.List(i, 8), "DD.MM.YYYY")
        Next
    End With

'    If ДатаАкта = 0 Then
'        MsgBox "Укажите дату акта"
'        Exit Sub
'    End If

End Sub





