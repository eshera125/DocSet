let
    Источник = Excel.Workbook(pWorkBook),
    т_База_актов_Table = Источник{[Item="qВсеДанныеВАкт",Kind="Table"]}[Data]
in
    т_База_актов_Table