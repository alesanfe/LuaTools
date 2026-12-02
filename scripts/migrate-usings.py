import re, glob

DOM = "using LuaTools.Domain;"
DOM_D = "using LuaTools.Domain.Downloads;"
APP = "using LuaTools.Application.Abstractions;"

files = [f.replace(chr(92), '/') for f in glob.glob('src/**/*.cs', recursive=True) + glob.glob('tests/**/*.cs', recursive=True)]
files = [f for f in files if '/obj/' not in f and '/bin/' not in f]

def ins(src, anchor, new):
    if new in src:
        return src
    if anchor in src:
        return src.replace(anchor, anchor + '\n' + new, 1)
    return src

n_changed = 0
for path in files:
    s = open(path, encoding='utf-8-sig').read()
    orig = s

    s = s.replace('using LuaToolsGui.Models;\n', DOM + '\n')

    if 'using LuaToolsGui.Services.Downloads;' in s:
        s = ins(s, 'using LuaToolsGui.Services.Downloads;', DOM_D)
    if 'using LuaToolsGui.Services.Platform;' in s:
        s = ins(s, 'using LuaToolsGui.Services.Platform;', APP)
    if 'using LuaToolsGui.Services.Sources;' in s:
        s = ins(s, 'using LuaToolsGui.Services.Sources;', APP)
    if 'using LuaToolsGui.Services;' in s:
        s = ins(s, 'using LuaToolsGui.Services;', DOM)
        s = ins(s, DOM, APP)
        s = ins(s, APP, DOM_D)

    s = re.sub(r'\bLuaToolsGui\.Models\.', 'LuaTools.Domain.', s)
    for t in ['JobSpec','DepotSpec','DownloadJob','DownloadKind','JobResult','DownloadAbortedException',
              'DownloadProgress','ProgressRelay','DownloadStatus','DownloadStateMachine',
              'QueueItemSnapshot','QueueSnapshot','DownloadHistoryRecord','ByteFormat','DownloadedFile']:
        s = re.sub(r'\bServices\.Downloads\.' + t + r'\b', 'LuaTools.Domain.Downloads.' + t, s)
        s = re.sub(r'\bLuaToolsGui\.Services\.Downloads\.' + t + r'\b', 'LuaTools.Domain.Downloads.' + t, s)
    for t in ['IDialogService','IRegistryService','IPlatformPaths','ITrayService','NullTrayService','IUiMarshaller']:
        s = re.sub(r'\bServices\.Platform\.' + t + r'\b', 'LuaTools.Application.Abstractions.' + t, s)
        s = re.sub(r'\bPlatform\.' + t + r'\b', 'Abstractions.' + t, s)
    for t, tgt in [('IProcessRunner','LuaTools.Application.Abstractions'),
                   ('ProcessRunResult','LuaTools.Application.Abstractions'),
                   ('IProviderSecrets','LuaTools.Application.Abstractions'),
                   ('DownloadedFile','LuaTools.Domain.Downloads'),('ExtractLimits','LuaTools.Domain'),
                   ('ExtractionResult','LuaTools.Domain'),('InspectedExecutable','LuaTools.Domain'),
                   ('ExecutableKind','LuaTools.Domain'),('SignatureStatus','LuaTools.Domain'),
                   ('AppFailure','LuaTools.Domain'),('FailureCategory','LuaTools.Domain')]:
        s = re.sub(r'\bServices\.' + t + r'\b', tgt + '.' + t, s)
        s = re.sub(r'\bLuaToolsGui\.Services\.' + t + r'\b', tgt + '.' + t, s)

    if s != orig:
        open(path, 'w', encoding='utf-8').write(s)
        n_changed += 1
print('changed files:', n_changed)
