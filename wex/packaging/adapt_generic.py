# SPDX-License-Identifier: Apache-2.0
# Copyright 2026 WineExplorer contributors
"""Adapt WinUI 3's system generic.xaml (MIT) for XamlShim: keep Microsoft's notice, add provenance, map the system
font to Selawik. usage: adapt_generic.py IN OUT COMMIT"""
import sys

src, out, commit = sys.argv[1], sys.argv[2], sys.argv[3]
text = open(src, encoding='utf-8-sig').read()
first_end = text.index('-->') + 3
notice = text[:first_end]
body = text[first_end:]
selawik = 'ms-appx:///Assets/Fonts/selawk.ttf#Selawik'
count = body.count('>XamlAutoFontFamily<') + body.count('"XamlAutoFontFamily"')
body = body.replace('>XamlAutoFontFamily<', '>' + selawik + '<').replace('"XamlAutoFontFamily"', '"' + selawik + '"')
if 'XamlAutoFontFamily' in body:
    raise SystemExit('unmapped XamlAutoFontFamily left')
# On Windows these are default styles (lowest precedence); merged into the application's resources they become
# implicit styles that also reach the templates of Uno's own window chrome. Left out until Uno registers them as
# default styles: the ContentPresenter one (Left/Top) shrank the window content to its desired size.
removed = []
for target in ('ContentPresenter',):
    start = body.find('    <Style TargetType="' + target + '">')
    if start < 0:
        raise SystemExit('style for ' + target + ' not found')
    end = body.index('</Style>', start) + len('</Style>')
    body = body[:start] + '    <!-- XamlShim: the default style for ' + target + ' is left out (see the header) -->' + body[end:]
    removed.append(target)
# Uno's ListViewItemPresenter is almost empty: the rows are made of ordinary elements instead (see the header)
for target in ('ListViewItem', 'GridViewItem'):
    style = '<Style TargetType="' + target + '" BasedOn="{StaticResource ' + target + '%s}" />'
    if body.count(style % 'RevealStyle') != 1:
        raise SystemExit('default style for ' + target + ' not found')
    body = body.replace(style % 'RevealStyle', style % 'Expanded')
    start = body.index('<Style TargetType="' + target + '" x:Key="' + target + 'Expanded">')
    groups = body.index('<VisualStateManager.VisualStateGroups>', start, body.index('</Style>', start))
    line = body.rindex('\n', 0, groups) + 1
    body = (body[:line] + '                        <VisualStateManager.CustomVisualStateManager>\n'
            '                            <shim:RowStates />\n'
            '                        </VisualStateManager.CustomVisualStateManager>\n\n' + body[line:])
root = 'xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">'
body = body.replace(root, root[:-1] + ' xmlns:shim="using:XamlShim.Abi">', 1)
header = (notice + '\n<!--\n'
          '  From https://github.com/microsoft/microsoft-ui-xaml (dxaml/xcp/dxaml/themes/generic.xaml, commit ' + commit + '):\n'
          '  the XAML framework\'s own default styles, which are the UWP system styles (Windows.UI.Xaml without WinUI 2).\n'
          '  XamlShim uses them so applications built against Windows.UI.Xaml look and measure as on Windows.\n'
          '  Changed for XamlShim: XamlAutoFontFamily (Segoe UI on Windows) is Selawik, an open metric-compatible font;\n'
          '  the default style for ContentPresenter (Left/Top) is left out: merged into the application resources these\n'
          '  default styles act as implicit styles and would also reach the templates of Uno\'s own window chrome;\n'
          '  the rows of ListView and GridView use the styles made of ordinary elements (ListViewItemExpanded, GridViewItemExpanded):\n'
          '  Uno\'s ListViewItemPresenter only shows the content, without padding, colours or a background that takes clicks;\n'
          '  RowStates keeps the rows of a read-only list in their Normal state, as Windows\' presenter does.\n'
          '-->')
open(out, 'w', encoding='utf-8', newline='\n').write(header + body.replace('\r\n', '\n'))
print(f'{count} font references mapped')
