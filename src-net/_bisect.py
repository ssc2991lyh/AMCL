import io, shutil, subprocess, os

XAML = 'Views/InstanceDetailPage.xaml'
shutil.copy(XAML, os.path.join(os.environ['TEMP'], 'detail_full.xaml'))
s = io.open(XAML, encoding='utf-8').read()

def build():
    r = subprocess.run(['dotnet', 'build', 'AMCL/AMCL.csproj', '-c', 'Release', '-v', 'q', '--nologo'],
                       cwd='..', capture_output=True, text=True)
    out = r.stdout + r.stderr
    if 'WMC9999' in out or 'error' in out.lower():
        return False, out
    return True, out

# 依次去掉可疑绑定，找到一个能编过的最小集
edits = [
    ('fullscreen-toggle',
     '''                                    <ToggleSwitch Grid.Row="2" Grid.Column="1" MinWidth="0"
                                                  OnContent="全屏启动" OffContent="窗口模式"
                                                  IsOn="{x:Bind VM.Fullscreen, Mode=TwoWay}" />''',
     '''                                    <ToggleSwitch Grid.Row="2" Grid.Column="1" MinWidth="0" IsOn="False" />'''),
    ('windowsize-x2',
     'Visibility="{x:Bind VM.WindowSizeVisible, Mode=OneWay}"',
     'Visibility="Visible"'),
    ('icon-caption',
     '''                                        <TextBlock Text="{x:Bind VM.IconCaption, Mode=OneWay}"
                                                   FontSize="11" Opacity="0.5" TextWrapping="Wrap"
                                                   Visibility="{x:Bind VM.HasIconCaption, Mode=OneWay}" />''',
     '''                                        <TextBlock Text="实例默认图标"
                                                   FontSize="11" Opacity="0.5" TextWrapping="Wrap" />'''),
    ('mod-shortcut',
     '''                                            Visibility="{x:Bind VM.ShowModShortcut, Mode=OneWay}" />''',
     '''                                            />'''),
]

removed = []
for tag, old, new in edits:
    while old in s:
        s = s.replace(old, new, 1)
        removed.append(tag)
    io.open(XAML, 'w', encoding='utf-8').write(s)
    ok, out = build()
    print(f"after removing {removed}: {'OK' if ok else 'FAIL'}")
    if ok:
        # 打印真实错误以确认
        print('Build OK with removals:', removed)
        break
else:
    print('STILL FAILING with all removals')
    shutil.copy(os.path.join(os.environ['TEMP'], 'detail_full.xaml'), XAML)
    print('restored full xaml')
