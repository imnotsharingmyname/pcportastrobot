"""Catch conflicting grid cells introduced when independent graphics options are merged."""
from pathlib import Path
import unittest
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]

class GraphicsLayoutTests(unittest.TestCase):
    def test_display_options_have_distinct_cells(self):
        path = ROOT/'AstroHybrid.App.Avalonia/Views/GraphicsView.axaml'
        doc = ET.parse(path)
        for grid in doc.iter('{https://github.com/avaloniaui}Grid'):
            rows = grid.attrib.get('RowDefinitions', '').split(',')
            occupied = {}
            for element in grid:
                row = int(element.attrib.get('Grid.Row','0'))
                column = int(element.attrib.get('Grid.Column','0'))
                self.assertLess(row, len(rows), 'Control outside declared grid rows')
                for r in range(row,row+int(element.attrib.get('Grid.RowSpan','1'))):
                    for c in range(column,column+int(element.attrib.get('Grid.ColumnSpan','1'))):
                        self.assertNotIn((r,c),occupied,'Overlapping graphics controls: '+str((r,c)))
                        occupied[r,c] = element.tag

if __name__ == '__main__': unittest.main()
