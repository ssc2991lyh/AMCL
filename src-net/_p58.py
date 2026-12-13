import io

p = 'Views/InstanceDetailPage.xaml'
s = io.open(p, encoding='utf-8').read()

# 1) 全屏开关 + 窗口大小条件显示
old = '''                                    <!-- 窗口尺寸 -->
                                    <TextBlock Grid.Row="2" Grid.Column="0" Text="窗口大小"
                                               Style="{StaticResource FieldLabelStyle}" />
                                    <StackPanel Grid.Row="2" Grid.Column="1" Orientation="Horizontal" Spacing="8">'''
new = '''                                    <!-- 全屏（默认不勾；勾了记住，全屏时不显示窗口大小） -->
                                    <TextBlock Grid.Row="2" Grid.Column="0" Text="全屏"
                                               Style="{StaticResource FieldLabelStyle}" />
                                    <ToggleSwitch Grid.Row="2" Grid.Column="1" MinWidth="0"
                                                  OnContent="全屏启动" OffContent="窗口模式"
                                                  IsOn="{x:Bind VM.Fullscreen, Mode=TwoWay}" />

                                    <!-- 窗口尺寸（只在窗口模式下显示） -->
                                    <TextBlock Grid.Row="3" Grid.Column="0" Text="窗口大小"
                                               Style="{StaticResource FieldLabelStyle}"
                                               Visibility="{x:Bind VM.WindowSizeVisible, Mode=OneWay}" />
                                    <StackPanel Grid.Row="3" Grid.Column="1" Orientation="Horizontal" Spacing="8"
                                                Visibility="{x:Bind VM.WindowSizeVisible, Mode=OneWay}">'''
assert old in s
s = s.replace(old, new, 1)

s = s.replace('''                                    <!-- 额外 JVM 参数 -->
                                    <TextBlock Grid.Row="3" Grid.Column="0" Text="额外 JVM 参数"''',
'''                                    <!-- 额外 JVM 参数 -->
                                    <TextBlock Grid.Row="4" Grid.Column="0" Text="额外 JVM 参数"''')
s = s.replace('''                                    <TextBox Grid.Row="3" Grid.Column="1" Grid.ColumnSpan="2"''',
'''                                    <TextBox Grid.Row="4" Grid.Column="1" Grid.ColumnSpan="2"''')

# 行定义补一行
s = s.replace('''                                        <RowDefinition Height="Auto" />
                                        <RowDefinition Height="Auto" />
                                        <RowDefinition Height="Auto" />
                                        <RowDefinition Height="Auto" />
                                    </Grid.RowDefinitions>

                                    <!-- 内存（默认跟随全局：按系统内存 + 当前空闲现算） -->''',
'''                                        <RowDefinition Height="Auto" />
                                        <RowDefinition Height="Auto" />
                                        <RowDefinition Height="Auto" />
                                        <RowDefinition Height="Auto" />
                                        <RowDefinition Height="Auto" />
                                    </Grid.RowDefinitions>

                                    <!-- 内存（默认跟随全局：按系统内存 + 当前空闲现算） -->''')

# 2) 图标文案
old2 = '''                                        <TextBlock Text="不设就用加载器默认图；换过之后列表卡片和页头都会跟着变。"
                                                   FontSize="11" Opacity="0.5" TextWrapping="Wrap" />'''
new2 = '''                                        <TextBlock Text="{x:Bind VM.IconCaption, Mode=OneWay}"
                                                   FontSize="11" Opacity="0.5" TextWrapping="Wrap"
                                                   Visibility="{x:Bind VM.HasIconCaption, Mode=OneWay}" />'''
assert old2 in s
s = s.replace(old2, new2, 1)

# 3) 模组快捷按钮（原版隐藏）
old3 = '''                                    <Button Grid.Row="0" Grid.Column="2" Content="模组" HorizontalAlignment="Stretch"
                                            Command="{x:Bind VM.OpenDirCommand}" CommandParameter="mods" />'''
new3 = '''                                    <Button Grid.Row="0" Grid.Column="2" Content="模组" HorizontalAlignment="Stretch"
                                            Command="{x:Bind VM.OpenDirCommand}" CommandParameter="mods"
                                            Visibility="{x:Bind VM.ShowModShortcut, Mode=OneWay}" />'''
assert old3 in s
s = s.replace(old3, new3, 1)

# 4) 探测行（ContentRow.PingText 是 ObservableProperty，OneWay 合法）
old4 = '''                                            <TextBlock Text="{x:Bind Subtitle}" FontSize="11" Opacity="0.5"
                                                       TextTrimming="CharacterEllipsis" />'''
new4 = '''                                            <TextBlock Text="{x:Bind Subtitle}" FontSize="11" Opacity="0.5"
                                                       TextTrimming="CharacterEllipsis" />
                                            <TextBlock Text="{x:Bind PingText, Mode=OneWay}" FontSize="11"
                                                       Opacity="0.6" TextTrimming="CharacterEllipsis"
                                                       Foreground="{ThemeResource AccentTextFillColorPrimaryBrush}"
                                                       Visibility="{x:Bind HasPingText, Mode=OneWay}" />'''
assert old4 in s
s = s.replace(old4, new4, 1)

io.open(p, 'w', encoding='utf-8').write(s)
print('detail xaml rebuilt')
