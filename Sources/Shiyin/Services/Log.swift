import os

/// 整個 app 共用的 log（Console：subsystem com.weiwei.shiyin）。不寫逐字稿、會議紀錄、錯誤訊息的內容
let log = Logger(subsystem: "com.weiwei.shiyin", category: "app")
