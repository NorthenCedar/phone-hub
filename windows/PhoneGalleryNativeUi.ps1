$bodyFont = [Drawing.Font]::new('Microsoft YaHei UI', 9.5)
$captionFont = [Drawing.Font]::new('Microsoft YaHei UI', 9)
$brandFont = [Drawing.Font]::new('Microsoft YaHei UI', 14, [Drawing.FontStyle]::Bold)
$headingFont = [Drawing.Font]::new('Microsoft YaHei UI', 17, [Drawing.FontStyle]::Bold)
$sectionFont = [Drawing.Font]::new('Microsoft YaHei UI', 10, [Drawing.FontStyle]::Bold)
$form.Font = $bodyFont

function New-GalleryButton([string]$Text, [string]$Glyph, [switch]$Primary, [switch]$Navigation) {
    $button = [NorthCedar.PhoneHub.GalleryButton]::new()
    $button.Glyph = $Glyph
    $button.Primary = $Primary.IsPresent
    $button.Navigation = $Navigation.IsPresent
    $button.AutoSize = $true
    $button.UseMnemonic = $false
    $button.MinimumSize = [Drawing.Size]::new(0, 36)
    $button.Padding = [Windows.Forms.Padding]::new(25, 0, 10, 0)
    $button.Margin = [Windows.Forms.Padding]::new(8, 0, 0, 0)
    $button.Text = $Text
    $button
}

function New-GalleryFrame([Drawing.Color]$BackColor) {
    $frame = [NorthCedar.PhoneHub.GalleryCard]::new()
    $frame.Dock = 'Fill'
    $frame.Margin = [Windows.Forms.Padding]::new(0)
    $frame.BackColor = $BackColor
    $frame.Padding = [Windows.Forms.Padding]::new(1)
    $frame
}

$tips = [Windows.Forms.ToolTip]::new()

$appLayout = [Windows.Forms.TableLayoutPanel]::new()
$appLayout.Dock = 'Fill'
$appLayout.BackColor = [Drawing.Color]::Transparent
$appLayout.Margin = [Windows.Forms.Padding]::new(0)
$appLayout.ColumnCount = 2
$appLayout.RowCount = 1
$null = $appLayout.ColumnStyles.Add([Windows.Forms.ColumnStyle]::new('Absolute', 224))
$null = $appLayout.ColumnStyles.Add([Windows.Forms.ColumnStyle]::new('Percent', 100))
$form.Controls.Add($appLayout)

$sidebar = [NorthCedar.PhoneHub.GalleryGlassLayout]::new()
$sidebar.Material = 'Rail'
$sidebar.Dock = 'Fill'
$sidebar.Margin = [Windows.Forms.Padding]::new(0)
$sidebar.Padding = [Windows.Forms.Padding]::new(14, 4, 14, 16)
$sidebar.BackColor = $theme::Rail
$sidebar.ForeColor = $theme::RailText
$sidebar.ColumnCount = 1
$sidebar.RowCount = 7
$null = $sidebar.ColumnStyles.Add([Windows.Forms.ColumnStyle]::new('Percent', 100))
$null = $sidebar.RowStyles.Add([Windows.Forms.RowStyle]::new('AutoSize'))
$null = $sidebar.RowStyles.Add([Windows.Forms.RowStyle]::new('AutoSize'))
$null = $sidebar.RowStyles.Add([Windows.Forms.RowStyle]::new('AutoSize'))
$null = $sidebar.RowStyles.Add([Windows.Forms.RowStyle]::new('Percent', 100))
foreach ($row in 4..6) { $null = $sidebar.RowStyles.Add([Windows.Forms.RowStyle]::new('AutoSize')) }
$appLayout.Controls.Add($sidebar, 0, 0)

$lights = [Windows.Forms.FlowLayoutPanel]::new()
$lights.Dock = 'Fill'
$lights.Height = 34
$lights.WrapContents = $false
$lights.Margin = [Windows.Forms.Padding]::new(1, 0, 0, 7)
$lights.BackColor = [Drawing.Color]::Transparent
foreach ($command in '关闭窗口', '最小化', '最大化') {
    $light = [NorthCedar.PhoneHub.GalleryCaptionButton]::new($command)
    $light.Size = [Drawing.Size]::new(20, 30)
    $light.Margin = [Windows.Forms.Padding]::new(0, 0, 1, 0)
    $tips.SetToolTip($light, $command)
    $lights.Controls.Add($light)
}
$maximizeLight = $lights.Controls[2]
$form.Add_Resize({
    $action = if ($form.WindowState -eq 'Maximized') { '还原窗口' } else { '最大化' }
    $maximizeLight.AccessibleName = $action
    $tips.SetToolTip($maximizeLight, $action)
})
$sidebar.Controls.Add($lights, 0, 0)

$brandRow = [NorthCedar.PhoneHub.GalleryGlassLayout]::new()
$brandRow.Material = 'Rail'
$brandRow.Dock = 'Fill'
$brandRow.Height = 54
$brandRow.Margin = [Windows.Forms.Padding]::new(5, 0, 4, 14)
$brandRow.ColumnCount = 2
$brandRow.RowCount = 1
$null = $brandRow.ColumnStyles.Add([Windows.Forms.ColumnStyle]::new('Absolute', 44))
$null = $brandRow.ColumnStyles.Add([Windows.Forms.ColumnStyle]::new('Percent', 100))
$mark = [Windows.Forms.PictureBox]::new()
$mark.Dock = 'Fill'
$mark.SizeMode = 'Zoom'
$mark.BackColor = [Drawing.Color]::Transparent
$mark.Margin = [Windows.Forms.Padding]::new(0, 4, 8, 7)
$brandBitmap = $windowIcon.ToBitmap()
$mark.Image = $brandBitmap
$brand = [Windows.Forms.Label]::new()
$brand.Dock = 'Fill'
$brand.Margin = [Windows.Forms.Padding]::new(2, 0, 0, 3)
$brand.Text = '手机互通'
$brand.TextAlign = 'MiddleLeft'
$brand.Font = $brandFont
$brand.AutoEllipsis = $true
$brand.ForeColor = $theme::RailText
$brand.BackColor = [Drawing.Color]::Transparent
$brand.UseCompatibleTextRendering = $true
$brandRow.Controls.Add($mark, 0, 0)
$brandRow.Controls.Add($brand, 1, 0)
$sidebar.Controls.Add($brandRow, 0, 1)

foreach ($group in @(@{ Row = 2; Text = '相册' }, @{ Row = 4; Text = '文件' })) {
    $caption = [Windows.Forms.Label]::new()
    $caption.Text = $group.Text
    $caption.AutoSize = $true
    $caption.Font = $captionFont
    $caption.BackColor = [Drawing.Color]::Transparent
    $caption.UseCompatibleTextRendering = $true
    $caption.ForeColor = $theme::RailMuted
    $caption.Margin = [Windows.Forms.Padding]::new(10, 13, 0, 8)
    $sidebar.Controls.Add($caption, 0, $group.Row)
}

$layout = [NorthCedar.PhoneHub.GalleryGlassLayout]::new()
$layout.Material = 'Paper'
$layout.Dock = 'Fill'
$layout.Margin = [Windows.Forms.Padding]::new(0)
$layout.Padding = [Windows.Forms.Padding]::new(23, 17, 23, 11)
$layout.BackColor = $theme::Paper
$layout.ColumnCount = 1
$layout.RowCount = 3
$null = $layout.ColumnStyles.Add([Windows.Forms.ColumnStyle]::new('Percent', 100))
$null = $layout.RowStyles.Add([Windows.Forms.RowStyle]::new('AutoSize'))
$null = $layout.RowStyles.Add([Windows.Forms.RowStyle]::new('Percent', 100))
$null = $layout.RowStyles.Add([Windows.Forms.RowStyle]::new('AutoSize'))
$appLayout.Controls.Add($layout, 1, 0)

$heading = [NorthCedar.PhoneHub.GalleryGlassLayout]::new()
$heading.Material = 'Paper'
$heading.Dock = 'Fill'
$heading.Height = 46
$heading.Margin = [Windows.Forms.Padding]::new(0, 0, 0, 15)
$heading.ColumnCount = 3
$heading.RowCount = 1
$null = $heading.ColumnStyles.Add([Windows.Forms.ColumnStyle]::new('AutoSize'))
$null = $heading.ColumnStyles.Add([Windows.Forms.ColumnStyle]::new('Percent', 100))
$null = $heading.ColumnStyles.Add([Windows.Forms.ColumnStyle]::new('Absolute', 109))
$null = $heading.RowStyles.Add([Windows.Forms.RowStyle]::new('Percent', 100))
$layout.Controls.Add($heading, 0, 0)
$bar = [Windows.Forms.FlowLayoutPanel]::new()
$bar.WrapContents = $false
$bar.FlowDirection = 'RightToLeft'
$bar.Dock = 'Fill'
$bar.Margin = [Windows.Forms.Padding]::new(0)
$bar.Padding = [Windows.Forms.Padding]::new(0, 5, 0, 0)
$bar.BackColor = [Drawing.Color]::Transparent
$heading.Controls.Add($bar, 2, 0)
$albumSelector = [NorthCedar.PhoneHub.GalleryAlbumList]::new()
$albumSelector.AccessibleName = '相册'
$albumSelector.Dock = 'Fill'
$albumSelector.BackColor = $theme::Rail
$albumSelector.ForeColor = $theme::RailText
$albumSelector.Margin = [Windows.Forms.Padding]::new(0)
$albumSelector.SetAlbums([string[]]@('所有照片'), [string[]]@(''), -1)
$sidebar.Controls.Add($albumSelector, 0, 3)
$locations = [ordered]@{'全部文件'=$root; '下载'="$root/Download"}
$folderButtons = @()
$fileRow = 5
foreach ($name in $locations.Keys) {
    $glyph = if ($name -eq '下载') { 'save' } else { 'folder' }
    $button = New-GalleryButton $name $glyph -Navigation
    $button.Tag = $locations[$name]
    $button.Dock = 'Fill'
    $button.TextAlign = 'MiddleLeft'
    $button.Margin = [Windows.Forms.Padding]::new(0, 2, 0, 0)
    $button.Add_Click({ param($sender, $eventArgs) Start-FileOperation 'List' $sender.Tag })
    $sidebar.Controls.Add($button, 0, $fileRow)
    $folderButtons += $button
    $fileRow++
}
$up = New-GalleryButton '' 'back'
$up.AccessibleName = '上一级'
$up.AutoSize = $false
$up.MinimumSize = [Drawing.Size]::Empty
$up.Size = [Drawing.Size]::new(34, 32)
$up.Margin = [Windows.Forms.Padding]::new(0, 0, 10, 0)
$up.Padding = [Windows.Forms.Padding]::new(0)
$up.Anchor = 'Left'
$tips.SetToolTip($up, '上一级')
$refresh = New-GalleryButton '刷新' 'refresh'
$up.Material = $refresh.Material = 'Paper'
$bar.Controls.Add($refresh)
$heading.Controls.Add($up, 0, 0)

$pathLabel = [Windows.Forms.Label]::new()
$pathLabel.Name = 'currentView'
$pathLabel.Dock = 'Fill'
$pathLabel.AutoSize = $false
$pathLabel.Margin = [Windows.Forms.Padding]::new(0, 0, 14, 0)
$pathLabel.Text = if ($InitialFolder) { '手机文件' } else { '所有照片' }
$pathLabel.TextAlign = 'MiddleLeft'
$pathLabel.UseMnemonic = $false
$pathLabel.BackColor = [Drawing.Color]::Transparent
$pathLabel.UseCompatibleTextRendering = $true
$pathLabel.Font = $headingFont
$pathLabel.AutoEllipsis = $true
$pathLabel.Add_TextChanged({ $tips.SetToolTip($pathLabel, $pathLabel.Text) })
$heading.Controls.Add($pathLabel, 1, 0)

$split = [NorthCedar.PhoneHub.GallerySplit]::new()
$split.Width = 940
$split.SplitterDistance = 600
$split.SplitterWidth = 16
$split.Panel1MinSize = 224
$split.Panel2MinSize = 228
$split.FixedPanel = 'Panel2'
$split.TabStop = $false
$split.Dock = 'Fill'
$split.Margin = [Windows.Forms.Padding]::new(0)
$layout.Controls.Add($split, 0, 1)
$listFrame = New-GalleryFrame $theme::Line
$split.Panel1.Controls.Add($listFrame)
$files = [NorthCedar.PhoneHub.GalleryList]::new()
$files.AccessibleName = '手机照片和文件'
$files.Dock = 'Fill'
$listFrame.Controls.Add($files)

$previewFrame = New-GalleryFrame $theme::Line
$split.Panel2.Controls.Add($previewFrame)
$previewLayout = [NorthCedar.PhoneHub.GalleryGlassLayout]::new()
$previewLayout.Material = 'Surface'
$previewLayout.Dock = 'Fill'
$previewLayout.Margin = [Windows.Forms.Padding]::new(0)
$previewLayout.Padding = [Windows.Forms.Padding]::new(14, 11, 14, 14)
$previewLayout.BackColor = $theme::Surface
$previewLayout.ColumnCount = 1
$previewLayout.RowCount = 4
$null = $previewLayout.ColumnStyles.Add([Windows.Forms.ColumnStyle]::new('Percent', 100))
$null = $previewLayout.RowStyles.Add([Windows.Forms.RowStyle]::new('AutoSize'))
$null = $previewLayout.RowStyles.Add([Windows.Forms.RowStyle]::new('Percent', 100))
$null = $previewLayout.RowStyles.Add([Windows.Forms.RowStyle]::new('AutoSize'))
$null = $previewLayout.RowStyles.Add([Windows.Forms.RowStyle]::new('AutoSize'))
$previewFrame.Controls.Add($previewLayout)
$previewHeading = [Windows.Forms.Label]::new()
$previewHeading.Dock = 'Fill'
$previewHeading.Height = 30
$previewHeading.Margin = [Windows.Forms.Padding]::new(0, 0, 0, 7)
$previewHeading.Font = $sectionFont
$previewHeading.TextAlign = 'MiddleLeft'
$previewHeading.AutoEllipsis = $true
$previewHeading.UseMnemonic = $false
$previewHeading.BackColor = [Drawing.Color]::Transparent
$previewHeading.UseCompatibleTextRendering = $true
$previewHeading.Text = '预览'
$previewHeading.Add_TextChanged({ $tips.SetToolTip($previewHeading, $previewHeading.Text) })
$previewLayout.Controls.Add($previewHeading, 0, 0)
$previewTitle = [Windows.Forms.Label]::new()
$previewTitle.Dock = 'Fill'
$previewTitle.Height = 24
$previewTitle.Margin = [Windows.Forms.Padding]::new(0)
$previewTitle.Font = $captionFont
$previewTitle.TextAlign = 'MiddleLeft'
$previewTitle.AutoEllipsis = $true
$previewTitle.ForeColor = $theme::Muted
$previewTitle.BackColor = [Drawing.Color]::Transparent
$previewTitle.UseCompatibleTextRendering = $true
$previewLayout.Controls.Add($previewTitle, 0, 2)
$preview = [NorthCedar.PhoneHub.GalleryImageStage]::new()
$preview.AccessibleName = '照片预览'
$preview.Dock = 'Fill'
$preview.Margin = [Windows.Forms.Padding]::new(0)
$preview.BackColor = $theme::Mat
$preview.Add_Paint({
    param($sender, $eventArgs)
    if ($sender.Image -or $sender.ClientSize.Height -lt 110) { return }
    $size = $theme::Pixels($sender, 32)
    $center = [int]($sender.ClientSize.Width / 2)
    $top = [int](($sender.ClientSize.Height - $size - $theme::Pixels($sender, 26)) / 2)
    $entry = Get-SelectedEntry
    $fileOnly = $entry -and !$entry.Directory -and !$entry.Photo
    $glyph = if ($fileOnly) { 'file' } else { 'image' }
    $iconBox = [Drawing.Rectangle]::new($center - [int]($size / 2), $top, $size, $size)
    $theme::DrawIcon($eventArgs.Graphics, $glyph, $iconBox, $theme::Muted)
    if (!$previewTitle.Text) {
        $hint = if ($fileOnly) { '可将文件保存到电脑' } else { '选择照片进行预览' }
        $hintBox = [Drawing.Rectangle]::new(0, $top + $size + 8, $sender.ClientSize.Width, $theme::Pixels($sender, 22))
        $theme::DrawLabel($eventArgs.Graphics, $hint, $captionFont, $hintBox, $theme::Muted, [Drawing.StringAlignment]::Center)
    }
})
$previewTitle.Add_TextChanged({ $preview.Invalidate() })
$previewLayout.Controls.Add($preview, 0, 1)
$actions = [Windows.Forms.TableLayoutPanel]::new()
$actions.ColumnCount = 2
$actions.RowCount = 2
$null = $actions.ColumnStyles.Add([Windows.Forms.ColumnStyle]::new('Percent', 50))
$null = $actions.ColumnStyles.Add([Windows.Forms.ColumnStyle]::new('Percent', 50))
$null = $actions.RowStyles.Add([Windows.Forms.RowStyle]::new('AutoSize'))
$null = $actions.RowStyles.Add([Windows.Forms.RowStyle]::new('AutoSize'))
$actions.AutoSize = $true
$actions.Dock = 'Fill'
$actions.Margin = [Windows.Forms.Padding]::new(0)
$actions.BackColor = [Drawing.Color]::Transparent
$actions.Padding = [Windows.Forms.Padding]::new(0)
$previewLayout.Controls.Add($actions, 0, 3)
$view = New-GalleryButton '在电脑打开' 'open'
$view.Dock = 'Fill'
$view.Margin = [Windows.Forms.Padding]::new(0, 0, 4, 0)
$actions.Controls.Add($view, 0, 1)
$copy = New-GalleryButton '复制图片  Ctrl+C' 'copy' -Primary
$copy.Dock = 'Fill'
$copy.Margin = [Windows.Forms.Padding]::new(0, 0, 0, 5)
$actions.Controls.Add($copy, 0, 0)
$actions.SetColumnSpan($copy, 2)
$save = New-GalleryButton '保存到电脑' 'save'
$save.Dock = 'Fill'
$save.Margin = [Windows.Forms.Padding]::new(4, 0, 0, 0)
$actions.Controls.Add($save, 1, 1)
$message = [Windows.Forms.Label]::new()
$message.Name = 'photoCount'
$message.Dock = 'Fill'
$message.Height = 31
$message.AutoEllipsis = $true
$message.UseMnemonic = $false
$message.TextAlign = 'MiddleLeft'
$message.Margin = [Windows.Forms.Padding]::new(0, 3, 0, 0)
$message.Font = $captionFont
$message.ForeColor = $theme::Muted
$message.BackColor = [Drawing.Color]::Transparent
$message.UseCompatibleTextRendering = $true
$message.Add_TextChanged({ $tips.SetToolTip($message, $message.Text) })
$layout.Controls.Add($message, 0, 2)

$script:compactGallery = $null
function Update-GalleryLayout {
    if ($form.WindowState -eq [Windows.Forms.FormWindowState]::Minimized) { return }
    $scale = $form.DeviceDpi / 96.0
    $compact = $form.ClientSize.Width -lt [int](1020 * $scale)
    if ($null -ne $script:compactGallery -and $compact -eq $script:compactGallery) { return }
    $script:compactGallery = $compact
    $sidebarWidth = if ($compact) { 180 } else { 224 }
    $edge = if ($compact) { 16 } else { 23 }
    $previewWidth = if ($compact) { 241 } else { 322 }
    $appLayout.ColumnStyles[0].Width = [int]($sidebarWidth * $scale)
    $layout.Padding = [Windows.Forms.Padding]::new([int]($edge * $scale), [int](17 * $scale),
        [int]($edge * $scale), [int](11 * $scale))
    $previewLayout.Padding = if ($compact) { [Windows.Forms.Padding]::new([int](10 * $scale)) } else {
        [Windows.Forms.Padding]::new([int](14 * $scale), [int](11 * $scale), [int](14 * $scale), [int](14 * $scale))
    }
    $appLayout.PerformLayout()
    $layout.PerformLayout()
    $latest = $split.ClientSize.Width - $split.SplitterWidth - $split.Panel2MinSize
    if ($latest -ge $split.Panel1MinSize) {
        $goal = $split.ClientSize.Width - $split.SplitterWidth - [int]($previewWidth * $scale)
        $split.SplitterDistance = [Math]::Clamp($goal, $split.Panel1MinSize, $latest)
    }
}
$form.Add_DpiChanged({ $script:compactGallery = $null })

