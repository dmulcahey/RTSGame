"""Assembly hooks for a pinned private proof. No workspace or restoration writes."""

if __name__ == '__main__':
    raise SystemExit('Use inspection/stage.py --assembly with --prepare or --attach and --owner')


def extend(source, replace):
    for anchor, hook in (
        ('            Save("menu");', '            AtlasAssembly.Begin(root,field.Lens);\n'),
        ('            foreach(var c in cameras)if(c.enabled&&c.targetTexture!=null)',
         '            AtlasAssembly.Observe();\n'),
    ):
        source = replace(source, anchor, hook + anchor)
    save = '                File.WriteAllBytes(root+"/"+label+".jpg",image.EncodeToJPG(95));'
    return replace(source, save, save+'\n                AtlasAssembly.Capture(label,Diagnostic,field.Company.Draw);')
