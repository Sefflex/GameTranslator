// SPDX-License-Identifier: AGPL-3.0-only
// CouchSubs'tan uyarlandı: CouchSubs (Copyright (C) 2026 Sinan Yorulmaz), AGPL-3.0, yazarının izniyle.
// Kaynak: couchsubs-android/app/src/main/java/com/couchsubs/mobile/packs/PackStore.kt (Android: PackStore.kt)

import Foundation
#if canImport(FoundationNetworking)
import FoundationNetworking
#endif

/// Sunucudaki bir paket (GET /v1/packs).
public struct RemotePack: Equatable, Sendable {
    public var id: String
    public var title: String
    public var version: Int64
    public var sha256: String
    public var size: Int64
    public var entries: Int

    public init(id: String, title: String, version: Int64, sha256: String, size: Int64, entries: Int) {
        self.id = id
        self.title = title
        self.version = version
        self.sha256 = sha256
        self.size = size
        self.entries = entries
    }
}

/// Paket indirilemedi; `status` HTTP kodu (429: sınır aşıldı), ağ hatasında nil.
public struct PackDownloadError: Error, CustomStringConvertible {
    public var status: Int?
    public var message: String

    public init(status: Int?, message: String) {
        self.status = status
        self.message = message
    }

    public var description: String { message }
}

/// Paket sunucusu (gerçeği `HTTPPackServer`; testlerde sahtesi).
public protocol PackServer {
    func list() throws -> [RemotePack]
    func download(_ id: String) throws -> Data
}

/// Sunucudaki yeni ve güncellenen oyun paketleri (ücretsiz, hesapsız): sunucudan indirilir, SHA-256 ile doğrulanıp
/// uygulamanın klasöründe saklanır, haftada bir yenilenir. Sürümü değişmeyen paket yeniden indirilmez; sunucudan kalkan
/// paket silinir. Bozuk ya da yarım dosya hiçbir zaman yüklenmez (önce geçici dosyaya yazılır, doğrulanınca yerine
/// konur). Uygulamayla gelen paketlerle aynı kimlikteki indirilmiş paket onların yerine geçer (bkz. GamePackLibrary).
///
/// `bundledHashes`: uygulamayla gelen paket dosyalarının SHA-256'ları (küçük harf hex). Sunucudaki paket bunlardan
/// biriyle aynıysa indirilmez (uygulamada zaten var); yalnız gerekince ve yenileme başına bir kez hesaplanır.
public final class PackStore: @unchecked Sendable {
    public static let refreshIntervalMs: Int64 = 7 * 24 * 60 * 60 * 1000
    /// CouchSubs'ın paket sunucusu (yazarının izniyle; aynı paket biçimi).
    public static let defaultURL = "https://couchsubs-packs.enmera.workers.dev"
    private static let manifestName = "packs.state"

    /// Küçük harf hex SHA-256.
    public static func sha256(_ data: Data) -> String { Digest.hex(Digest.sha256(data)) }

    /// `bundled`: sunucudaki sürüm uygulamayla gelenle aynı; dosyası yok.
    public struct Local: Equatable, Sendable {
        public var id: String
        public var title: String
        public var version: Int64
        public var sha256: String
        public var bundled: Bool = false
    }

    /// Yenilemenin sonucu: indirilen ve silinen paketler; `skipped` true ise süresi gelmediği için bakılmadı.
    public struct Refresh: Equatable, Sendable {
        public var downloaded: [String] = []
        public var removed: [String] = []
        public var skipped = false
    }

    private let directory: URL
    private let server: PackServer
    private let clock: () -> Int64
    private let bundledHashes: () throws -> Set<String>
    private let lock = NSLock()
    private let files_ = FileManager.default

    /// `clock`: Unix zamanı, milisaniye.
    public init(directory: URL, server: PackServer, clock: @escaping () -> Int64 = { Int64(Date().timeIntervalSince1970 * 1000) },
                bundledHashes: @escaping () throws -> Set<String> = { [] }) {
        self.directory = directory
        self.server = server
        self.clock = clock
        self.bundledHashes = bundledHashes
    }

    /// Klasör (GamePackLibrary'nin kullanıcı klasörü olarak verilir).
    public var folder: URL { directory }

    private func locked<T>(_ body: () throws -> T) rethrows -> T {
        lock.lock()
        defer { lock.unlock() }
        return try body()
    }

    /// Doğrulanmış, yüklenmeye hazır paket dosyaları.
    public func files() -> [URL] {
        locked { manifest().packs.filter { !$0.bundled }.map { packFile($0.id) }.filter { isFile($0) } }
    }

    public func installed() -> [Local] { locked { manifest().packs.filter { !$0.bundled } } }

    public var lastCheck: Int64 { locked { manifest().checked } }

    /// Süresi geldiyse (ya da `force`) sunucuya bakar ve değişen paketleri indirir (bloklar). Liste alınamazsa hata
    /// fırlatır, elde olanlar kalır; inemeyen paket bir sonraki açılışta yeniden denenir.
    @discardableResult
    public func refresh(force: Bool = false) throws -> Refresh {
        try locked { () throws -> Refresh in
            let (checked, current) = manifest()
            if !force && !current.isEmpty && clock() - checked < Self.refreshIntervalMs { return Refresh(skipped: true) }
            let remote = try server.list()
            try files_.createDirectory(at: directory, withIntermediateDirectories: true)
            var kept: [Local] = []
            var downloaded: [String] = []
            var bundled: Set<String>?
            for pack in remote {
                let existing = current.first { $0.id == pack.id }
                let file = packFile(pack.id)
                let sameVersion = existing.map { $0.version == pack.version && $0.sha256.lowercased() == pack.sha256.lowercased() } ?? false
                if let existing, existing.bundled, sameVersion {
                    kept.append(existing)
                    continue
                }
                if let existing, !existing.bundled, sameVersion, isFile(file),
                   let data = try? Data(contentsOf: file), Self.sha256(data) == pack.sha256.lowercased() {
                    kept.append(existing)
                    continue
                }
                // Uygulamayla gelen paketin aynısı indirilmez.
                let inApp: Set<String>
                if let bundled { inApp = bundled } else {
                    inApp = (try? bundledHashes()) ?? []
                    bundled = inApp
                }
                if inApp.contains(pack.sha256.lowercased()) {
                    try? files_.removeItem(at: file)
                    kept.append(Local(id: pack.id, title: pack.title, version: pack.version, sha256: pack.sha256.lowercased(), bundled: true))
                    continue
                }
                // Bu paket şimdi inmedi ya da bozuk indi: eski sürümü varsa o kalır, sonraki yenilemede yeniden denenir.
                func keepOld() {
                    if var existing, !existing.bundled, isFile(file) {
                        existing.version = -1
                        kept.append(existing)
                    }
                }
                let data: Data
                do {
                    data = try server.download(pack.id)
                } catch is PackDownloadError {
                    keepOld()
                    continue
                }
                if Self.sha256(data) != pack.sha256.lowercased() {
                    keepOld()
                    continue
                }
                let temporary = directory.appendingPathComponent("\(pack.id).download")
                try data.write(to: temporary)
                try? files_.removeItem(at: file)
                try files_.moveItem(at: temporary, to: file)
                kept.append(Local(id: pack.id, title: pack.title, version: pack.version, sha256: pack.sha256.lowercased()))
                downloaded.append(pack.id)
            }
            let removed = current.filter { local in !local.bundled && !remote.contains { $0.id == local.id } }.map(\.id)
            for id in removed { try? files_.removeItem(at: packFile(id)) }
            // Bir paket inemediyse (sürüm -1) bir sonraki açılışta yeniden denensin diye kontrol zamanı ilerletilmez.
            let retry = kept.contains { $0.version == -1 }
            try writeManifest(retry ? checked : clock(), kept)
            return Refresh(downloaded: downloaded, removed: removed)
        }
    }

    /// "İndirilen paketleri sil".
    public func clear() {
        locked {
            for item in (try? files_.contentsOfDirectory(at: directory, includingPropertiesForKeys: nil)) ?? [] {
                try? files_.removeItem(at: item)
            }
        }
    }

    private func packFile(_ id: String) -> URL { directory.appendingPathComponent("\(id).json.gz") }

    private func isFile(_ url: URL) -> Bool {
        var directory: ObjCBool = false
        return files_.fileExists(atPath: url.path, isDirectory: &directory) && !directory.boolValue
    }

    private static func int64(_ value: Any?) -> Int64 {
        if let value = value as? Int64 { return value }
        if let value = value as? Int { return Int64(value) }
        if let value = value as? Double { return Int64(value) }
        if let value = value as? NSNumber { return value.int64Value }
        return 0
    }

    private func manifest() -> (checked: Int64, packs: [Local]) {
        let url = directory.appendingPathComponent(Self.manifestName)
        guard let data = try? Data(contentsOf: url),
              let json = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any] else { return (0, []) }
        let packs = (json["packs"] as? [Any] ?? []).compactMap { $0 as? [String: Any] }.compactMap { item -> Local? in
            guard let id = item["id"] as? String else { return nil }
            let bundled = (item["bundled"] as? Bool) ?? (item["bundled"] as? NSNumber)?.boolValue ?? false
            return Local(id: id, title: item["title"] as? String ?? id, version: Self.int64(item["version"]),
                         sha256: item["sha256"] as? String ?? "", bundled: bundled)
        }
        return (Self.int64(json["checked"]), packs)
    }

    private func writeManifest(_ checked: Int64, _ packs: [Local]) throws {
        let json: [String: Any] = [
            "checked": checked,
            "packs": packs.map { ["id": $0.id, "title": $0.title, "version": $0.version, "sha256": $0.sha256, "bundled": $0.bundled] as [String: Any] },
        ]
        let data = try JSONSerialization.data(withJSONObject: json)
        let target = directory.appendingPathComponent(Self.manifestName)
        let temporary = directory.appendingPathComponent(Self.manifestName + ".tmp")
        try data.write(to: temporary)
        try? files_.removeItem(at: target)
        try files_.moveItem(at: temporary, to: target)
    }
}

/// Paket sunucusu: GET /v1/packs (liste), GET /v1/packs/{id} (gzip'li paket). Bloklar; ana iş parçacığından çağrılmaz.
public final class HTTPPackServer: PackServer, @unchecked Sendable {
    private let baseURL: String
    private let session: URLSession

    public init(baseURL: String = PackStore.defaultURL, session: URLSession = .shared) {
        self.baseURL = baseURL
        self.session = session
    }

    public func list() throws -> [RemotePack] {
        let body = try request("\(baseURL)/v1/packs", timeout: 15)
        guard let json = (try? JSONSerialization.jsonObject(with: body)) as? [String: Any] else {
            throw PackDownloadError(status: nil, message: "bad list")
        }
        return (json["packs"] as? [Any] ?? []).compactMap { $0 as? [String: Any] }.compactMap { item in
            guard let id = item["id"] as? String, let sha = item["sha256"] as? String else { return nil }
            func number(_ key: String) -> Int64 {
                if let v = item[key] as? Int { return Int64(v) }
                if let v = item[key] as? Double { return Int64(v) }
                if let v = item[key] as? NSNumber { return v.int64Value }
                return 0
            }
            return RemotePack(id: id, title: item["title"] as? String ?? "", version: number("version"), sha256: sha,
                              size: number("size"), entries: Int(number("entries")))
        }
    }

    public func download(_ id: String) throws -> Data {
        let escaped = id.addingPercentEncoding(withAllowedCharacters: .urlPathAllowed) ?? id
        return try request("\(baseURL)/v1/packs/\(escaped)", timeout: 60)
    }

    private func request(_ address: String, timeout: TimeInterval) throws -> Data {
        guard let url = URL(string: address) else { throw PackDownloadError(status: nil, message: "bad url") }
        var request = URLRequest(url: url)
        request.timeoutInterval = timeout
        let done = DispatchSemaphore(value: 0)
        var outcome: Result<Data, PackDownloadError> = .failure(PackDownloadError(status: nil, message: "network"))
        session.dataTask(with: request) { data, response, error in
            defer { done.signal() }
            if let error {
                outcome = .failure(PackDownloadError(status: nil, message: error.localizedDescription))
                return
            }
            let status = (response as? HTTPURLResponse)?.statusCode ?? 0
            if !(200...299).contains(status) {
                outcome = .failure(PackDownloadError(status: status, message: "HTTP \(status)"))
                return
            }
            outcome = .success(data ?? Data())
        }.resume()
        done.wait()
        return try outcome.get()
    }
}
