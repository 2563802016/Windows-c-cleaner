use regex::Regex;
use std::sync::LazyLock;
pub static BUCKET: LazyLock<Regex> = LazyLock::new(|| {
    Regex::new(r"(?i)^(?:cache(?:s|2|_data)?|(?:html|cef|level|web|media|blob|image|file|disk|shader|asset|net|resource|app|video|audio|thumbnail)[ _-]?cache(?:[_.-](?:old|[0-9]+))?|code cache|gpuCache|shadercache|dxcache|glcache|grshadercache|dawncache|graphitedawncache|vkcache|localcache|cacheddata|cachestorage|httpcache|webcache(?:_\d+)?|temp|tempstate|tmp|logs?|crash(?:es|pad|dumps)|dumps|squirreltemp|updates?|updatepackages|updater|downloadcache|crx_cache|component_crx_cache|_cacache|[^\s\\]+[-_]updater)$").unwrap()
});
pub static CACHE_NAME: LazyLock<Regex> = LazyLock::new(|| {
    Regex::new(r"(?i)(?:cache(?:s|d|data|files|store|storage|dir|folder)?(?:$|[ ._-]|\d)|缓存|^临时文件$|^\.?tmp$|[._-](?:tmp|temp|dumps?)$)").unwrap()
});
pub static LOG_FOLDER: LazyLock<Regex> = LazyLock::new(|| {
    Regex::new(r"(?i)(?:^|[ ._-])(?:x?logs?|log[ _-]?files?|日志|运行日志|诊断日志)(?:[._-]\d+)*$|^(?:app|client|debug|error|trace|crash|diagnostic|runtime|sdk|user|web|network)logs?$|(?-i:[a-z\d]Logs?)$").unwrap()
});
pub static LOOSE_NAME: LazyLock<Regex> = LazyLock::new(|| {
    Regex::new(r"(?i)\.(cache|tmp|temp|dmp|mdmp|hdmp|crdownload|part|partial)$").unwrap()
});
pub static PRIVATE_AREA: LazyLock<Regex> = LazyLock::new(|| {
    Regex::new(r"(?i)(?:^|\\)(?:savegames?|saved games|saves|backups?|history|profiles? backups|sessions?|documents|pictures|videos|downloads|attachments?|messages|userdata|vault|wallet|mods|projects|\.git|node_modules|\.venv|packages|programs|virtualstore|windows|system32|drivers|installer|recovery)(?:\\|$)").unwrap()
});
pub static SAVED_DATA: LazyLock<Regex> =
    LazyLock::new(|| Regex::new(r"(?i)^(?:savegames?|saved games|saves|存档|游戏存档)$").unwrap());
pub static WEB_CONTAINER: LazyLock<Regex> = LazyLock::new(|| {
    Regex::new(r"(?i)^(?:(?:html|cef|web|browser|disk|media|image|file|shader|net|resource|app|video|audio|thumbnail)[ _-]?)?cache(?:[_.-](?:old|[0-9]+))?$").unwrap()
});
pub static DATA_FILE: LazyLock<Regex> = LazyLock::new(|| {
    Regex::new(r"(?i)^(?:[0-9a-f]{16}_[0-9s]|f_[0-9a-f]{6}|data_[0-3])$").unwrap()
});
pub static DATABASE_PATH: LazyLock<Regex> = LazyLock::new(|| {
    Regex::new(r"(?i)(?:^|\\)(?:[^\\]*(?:leveldb|rocksdb)|indexeddb|session storage|local storage|databases?|db|db_storage|wal|journal|transactions?)(?:\\|$)").unwrap()
});
pub static DATABASE_NAME: LazyLock<Regex> = LazyLock::new(|| {
    Regex::new(r"(?i)^(?:\d{6}|(?:ib_)?logfile\d*|(?:.*[._-])?(?:db|sqlite\d*|ldb|wal|journal|binlog|transaction))\.log(?:$|[._-])").unwrap()
});
pub static PRIVATE_LOG: LazyLock<Regex> = LazyLock::new(|| {
    Regex::new(r"(?i)(?:^|\\)(?:chats?|chat[ _-]?(?:logs?|history)|messages?|msg|attachments?|filestorage|file[ _-]?recv|history|backups?|sessions?|login|credentials|wallet|vault|saved games|savegames?|saves?|存档|聊天记录|聊天日志)(?:\\|$)").unwrap()
});
pub static HASH_NAME: LazyLock<Regex> =
    LazyLock::new(|| Regex::new(r"(?i)^[a-f0-9]{16,64}(?:\.\w{1,5})?$").unwrap());
pub static EXE_SKIP: LazyLock<Regex> = LazyLock::new(|| {
    Regex::new(r"(?i)^(?:unins|uninst|setup|install|update|crash|helper)").unwrap()
});
pub static NO_FILE: LazyLock<Regex> = LazyLock::new(|| {
    Regex::new(r"(?i)^(?:ntuser\..*|usrclass\.dat.*|desktop\.ini|bootmgr|bootnxt|bcd(?:\..*)?|ntldr|pagefile\.sys|hiberfil\.sys|swapfile\.sys)$|\.(?:sys|exe|dll|ocx|drv|com|bat|cmd|ps1|cpl|msi|msp|msu|inf|cat|mui|vxd|efi|scr|reg|hiv|vhdx?|wim|esd|ax|tsp|pyd|node|manifest|lnk|url|vbs|js|wsf|sdi|rom|firmware)$").unwrap()
});
pub static NO_FOLDER: LazyLock<Regex> = LazyLock::new(|| {
    Regex::new(r"(?i)(?:^|\\)(?:windows(?:\.old)?|system32|syswow64|winsxs|drivers?|driverstore|boot|efi|recovery|installer|config\.msi|system volume information|windowsapps|systemapps|windows defender|microsoft defender|package cache|microsoft shared|common files|systemresources|servicing|catroot2?|cryptneturlcache|ngc|protect|credentials|vault|history|[^\\]*leveldb|indexeddb|session storage|local storage|saves?|savegames?|saved games|游戏存档|存档|\$[^\\]*)(?:\\|$)|\\Microsoft\\(?:Windows[^\\]*|Crypto|SystemCertificates|Protect|Network|Boot|Provisioning|AppRepository)(?:\\|$)|\\Packages\\(?:MicrosoftWindows\.|MicrosoftCorporationII\.|Microsoft\.(?:WinAppRuntime|Windows|SecHealthUI|AAD|VCLibs|NET\.|UI\.Xaml))").unwrap()
});
pub static VERSION_NAME: LazyLock<Regex> =
    LazyLock::new(|| Regex::new(r"(?i)^(?:app[-_ ]?|v)?(\d+(?:\.\d+){1,3})$").unwrap());
pub static CACHE_LEAF: LazyLock<Regex> = LazyLock::new(|| {
    Regex::new(r"(?i)\\(?:Cache|Code Cache|GPUCache|ShaderCache|GrShaderCache|GraphiteDawnCache|DawnCache|DXCache|GLCache|VkCache|entries|content-v2|http-v2)$").unwrap()
});
pub static LOG_NAME: LazyLock<Regex> = LazyLock::new(|| {
    Regex::new(r"(?i)\.(?:xlog|log)(?:[._-]\d+)*(?:\.(?:old|bak|gz|bz2|xz|zst|txt))?$").unwrap()
});
