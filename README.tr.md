<p align="center"><img src="Resources/Brand/NashiIcon.png" width="128" alt="Nashi"></p>
<h1 align="center">Nashi</h1>
<p align="center">macOS ve Windows için yerel dosya dönüştürme, düzenleme ve sürükle-çark uygulaması.</p>
<p align="center">
  <a href="https://github.com/orkunisitmak/nashi-app/releases/latest">Son sürüm</a> ·
  <a href="https://orkunisitmak.github.io/nashi-app/tr/#playground">Web demosu</a> ·
  <a href="https://orkunisitmak.github.io/nashi-app/tr/">Türkçe rehber</a> ·
  <a href="README.md">English</a> ·
  <a href="SECURITY.md">Güvenlik</a>
</p>

Nashi, bilgisayarındaki dosyaları sürükle-çark menüleri, klavye kısayolları ve Ana Sayfa/Kitaplık çalışma alanıyla yerelde dönüştürmeni ve düzenlemeni sağlayan açık kaynaklı bir masaüstü uygulamasıdır. **46 girdi formatı**, **300 dönüşüm yolu**, **27 araç** ve **6 dosya işlemi** sunar; herkese açık web medyası indirme, canlı ilerleme ve imzalı otomatik güncelleme özelliklerini içerir.

Hiçbir şey kurmadan [etkileşimli web demosunda](https://orkunisitmak.github.io/nashi-app/tr/#playground) 27 aracın tamamını deneyebilirsin (desteklenen görsel, PDF ve ses çıktıları gerçektir; yalnızca masaüstünde çalışan işlemler önizleme olarak işaretlenir).

Nashi, [Tangerine](https://tangerineformac.com/) uygulamasının sürükle-çark etkileşiminden esinlenerek bağımsız biçimde geliştirilmiştir. Tangerine veya LEAP STUDIO ile herhangi bir bağlantısı yoktur; referans uygulamaya ait binary dosyalar veya görseller içermez.

## Demo

[![Nashi gerçek ekran kaydı: Finder sürükleme, wheel, dönüştürme, crop ve video trim](docs/assets/showcase/nashi-demo.gif?v=50e9219b2083)](https://orkunisitmak.github.io/nashi-app/tr/#demo)

**[95 saniyelik ekran kaydını izle](https://orkunisitmak.github.io/nashi-app/tr/#demo)** · **[English demo](https://orkunisitmak.github.io/nashi-app/#demo)** · [MP4 aç / indir](https://orkunisitmak.github.io/nashi-app/assets/showcase/nashi-demo.mp4?v=50e9219b2083)

macOS 0.7.3 üzerinde kaydedilmiş gerçek kullanım görüntüsü: Finder’dan dosya sürükleme, çarktan JPG’ye dönüştürme, görsel kırpma ve In/Out tutamaçlarıyla video kısaltma. Beklemeler ve uzun önizlemeler kısaltıldı; kalan adımlar normal hızda oynar. Video oynatıcıda Türkçe ve İngilizce altyazı vardır.

| macOS · Ana Sayfa | macOS · Görseli Kırp |
| :---: | :---: |
| [![Nashi Mac ana ekranı](docs/assets/showcase/mac-home.png)](docs/assets/showcase/mac-home.png) | [![Kare seçim ve oran kontrolleriyle Nashi kırpma editörü](docs/assets/showcase/mac-crop.png)](docs/assets/showcase/mac-crop.png) |
| **macOS · Videoyu Kısalt** | **Windows · 0.7.5** |
| [![In/Out tutamaçları ve seçilen aralıkla Nashi video trim editörü](docs/assets/showcase/mac-trim.png)](docs/assets/showcase/mac-trim.png) | [![Koyu temada yerel Windows 0.7.5 ana ekranı](docs/assets/showcase/windows-home-preview.png)](docs/assets/showcase/windows-home-preview.png) |

Windows ekran görüntüsü, [PR #1](https://github.com/orkunisitmak/nashi-app/pull/1) ile doğrulanan ve yayınlanan 0.7.5 sürümünün yerel arayüz testinden alınmıştır. Demo dosyaları yalnızca Nashi’nin kendi görsellerini içerir; kişisel dosya veya hesap bilgisi gösterilmez.

## Özellikler

macOS ve Windows, [FeatureCatalog.json](Resources/FeatureCatalog.json) içinde tanımlı aynı 46 formatlık ve 27 araçlık kataloğu paylaşır.

- **Görseller** (`JPG`, `PNG`, `WebP`, `HEIC`, `TIFF`, `AVIF`, `BMP`; `SVG` yalnızca girdi) — Görsel formatları arasında ve PDF’ye dönüştürme. `JPG`, `PNG`, `WebP`, `HEIC` ve `TIFF` için araçlar: Sıkıştır, Meta Veriler, Fotoğrafı Düzenle, Fotoğrafı İşaretle, Arka Plan Ekle, Görseli Kırp ve Fotoğrafı Sansürle; birden çok dosyada PDF Oluştur ve Kolaj Oluştur (bu ikisi `SVG` de kabul eder). QR Kodlarını Oku tüm görsel formatlarında çalışır.
- **Video** (`MP4`, `MOV`, `MKV`, `WebM`, `AVI`, `WMV`, `GIF`) — Bu formatlar arasında dönüştürme ve `GIF` dışındakilerden ses çıkarma (`MP3`, `M4A`, `WAV`, `FLAC`, `OGG`). `MP4`, `MOV` ve `MKV` için araçlar: Sıkıştır, Meta Veriler, Sesi Kaldır, Videoyu Kısalt, Videoyu Kırp, Video Hızını Değiştir, Videodan Kare Al, Videoyu Böl, Videoyu Sansürle ve birden çok dosyada Videoları Birleştir. `GIF` için meta veri temizleme ve QR okuma desteklenir.
- **Ses** (`MP3`, `M4A`, `WAV`, `FLAC`, `OGG`, `OPUS`, `AIFF`, `WMA`) — 8 ses formatının tümü arasında dönüştürme. `MP3`, `M4A`, `WAV` ve `FLAC` için araçlar: Sıkıştır, Meta Veriler, Ses Düzeyini Eşitle, Sesi Görselleştir, Sesi Kırp, Ses Kanallarını Dönüştür ve Sese Bip Ekle.
- **PDF ve belgeler** (`PDF`, `DOCX`, `Pages`, `PPT`, `PPTX`, `TXT`, `MD`, `RTF`, `RTFD`, `textClipping`, `HTML`, `EPUB`) — `PDF` dosyalarını `DOCX`, `Pages`, `PPTX`, `XLSX`, `JPG`, `PNG`, `EPUB`, `TXT` veya `MD` olarak kaydetme. Metin belgelerini ve `EPUB` dosyalarını `PDF`, `DOCX`, `Pages` ve diğer metin formatlarına, sunumları `PDF`, `JPG` veya `PNG`’ye, `HTML` dosyalarını `PDF`’ye dönüştürme. PDF araçları: Sıkıştır, Meta Veriler, PDF’yi Böl, PDF’yi Düzenle, PDF’leri Birleştir ve QR Kodlarını Oku.
- **E-tablolar** (`XLSX`, `ODS`, `CSV`, `TSV`; `XLS` yalnızca girdi) — E-tablo formatları arasında ve PDF’ye dönüştürme.
- **Arşivler ve altyazılar** (`ZIP`, `TAR`, `GZIP`; `RAR` yalnızca girdi; `SRT`, `VTT`) — Arşiv formatları arasında dönüştürme, Arşivi Aç, `SRT` ile `VTT` arasında dönüştürme ve ikisini de `TXT` olarak kaydetme.
- **Masaüstü iş akışları ve web indirmeleri** — Dönüştürme, araçlar ve 6 dosya işlemi (Paylaş / Windows Paylaş, Yüzen Pencere, Kopyala, Taşı, Yolu Kopyala, Terminal) için sürükle-çark menüleri; kopyalanmış herkese açık bağlantıları indirme; 8 düzenli pencere yerleştirme çarkı; son 50 çıktı ve pano aktarımını tutan Kitaplık; Sistem, Açık ve Koyu tema.

## İndirme ve ilk açılış

- **macOS (Apple Silicon, macOS 13+):** [Nashi-macOS-arm64.zip](https://github.com/orkunisitmak/nashi-app/releases/latest/download/Nashi-macOS-arm64.zip) dosyasını indir, arşivden çıkar, `Nashi.app` uygulamasını Uygulamalar klasörüne taşı ve aç.
- **Windows (x64):** [Nashi-Windows-x64.zip](https://github.com/orkunisitmak/nashi-app/releases/latest/download/Nashi-Windows-x64.zip) arşivinin tamamını kendine ait, yazılabilir bir klasöre çıkar ve `Nashi.exe` dosyasını çalıştır. Uygulama kendi çalışma zamanını içerir (.NET 10 / WPF); ayrıca .NET kurmak gerekmez. Taşınabilir güncellemelerin uygulamayı güvenle değiştirebilmesi için klasörün bütünlüğünü koru; Kitaplık ve ayarlar uygulama klasörü dışında, `%LOCALAPPDATA%\Nashi` altında saklanır. Ayrıntılar için [Windows özellikleri ve farkları](windows/README.md) ve [masaüstü eşlik belgesine](docs/DESKTOP-PARITY.md) bakabilirsin.

### İlk açılış ve imza notu

Bu ilk açık sürümlerde Apple notarization veya Windows Authenticode yayıncı imzası bulunmaz. İşletim sistemi ilk açılışta onay isteyebilir (macOS için [Apple kılavuzuna](https://support.apple.com/en-us/102445) bakabilirsin). Nashi sistem güvenlik ayarlarını kapatmaz ve kurulum için yönetici yetkisi istemez. Resmi sürümler SHA-256 doğrulama özetleriyle yayınlanır; tek başına bir CI çıktısı resmi imzalı güncelleme sayılmaz.

### İsteğe bağlı çalışma zamanı araçları

Temel yerel görsel ve PDF özellikleri (Windows’ta ek olarak ZIP) hemen çalışır. İlk açılışta **Kurulumu tamamla → Eksik araçları indir** adımı, Medya (`FFmpeg`/`ffprobe`, `yt-dlp`, `Deno`) ve Office (`LibreOffice`) gruplarını doğrudan kendi resmi kaynaklarından indirir ve kurulumdan önce sabitlenmiş SHA-256 özetlerini doğrular.

- Bilgisayarında zaten kurulu araçlar korunur; iptal veya hata sonrasında yalnızca eksik grup yeniden denenebilir.
- **Araçlar hazır** durumu iki grup da kullanılabilir olduğunda görünür.
- Kesin sürümler, indirme adresleri, SHA-256 özetleri ve lisanslar [docs/dependencies.md](docs/dependencies.md) dosyasında yer alır.

macOS’ta Nashi, elle kurulmuş araçları da standart konumlarda otomatik algılar: Homebrew (`/opt/homebrew/bin`, `/opt/homebrew/opt/ffmpeg-full/bin`), `/usr/local/bin`, MacPorts (`/opt/local/bin`), `/Applications/LibreOffice.app` ve kullanıcı dizinindeki Deno (`~/.deno/bin/deno`). Bu kurulumlar için sembolik bağlantı oluşturmak gerekmez.

## Kısayollar

| İşlem | macOS | Windows |
| --- | --- | --- |
| Sürükleme çarkı: dönüştür / araçlar / dosya işlemleri | `Shift` / `Command` / `Control` | `Shift` / `Ctrl` / `Alt` |
| Kopyalanan herkese açık bağlantıyı indir | `Control+Shift+D` | `Ctrl+Shift+D` |
| Dosya seç | `Command+O` | `Ctrl+O` |
| Dosya, klasör, metin, görsel veya bağlantı yapıştır | `Command+V` | `Ctrl+V` |
| Seçili dosyalar için çarkı aç | `Return` veya `Command+Return` | `Enter`, `Ctrl+Enter` veya `Ctrl+Space` |
| Ana Sayfa / Kitaplık geçişi | `Command+1` / `Command+2` | `Ctrl+1` / `Ctrl+2` |
| Kitaplıkta ara | `Command+F` | `Ctrl+F` |
| Kitaplık öğesi: gezin / önizle / yeniden kullan | `Yukarı`/`Aşağı`, `Space`, `Return` | `Yukarı`/`Aşağı`, `Space`, `Enter` |
| Seçili dosyaları Ana Sayfa listesinden kaldır (asılları silinmez) | — | `Delete` |
| Sürüklenen pencereyi yerleştir (8 düzen) | Sürüklerken `Shift` veya `Command` | Sürüklerken `Shift` veya `Alt` |
| Ayarlar / Güncellemeleri denetle | `Command+,` / `Command+U` | `Ctrl+,` / `Ctrl+U` |
| Medya editörü: oynat-duraklat / seçili aralığı oynat | `Space` / `Shift+Space` | `Space` / `Shift+Space` |
| Medya editörü: 1 sn atla / kare adımı (seste 0,1 sn) | `Sol`/`Sağ` / `Shift+Sol`/`Sağ` | `Sol`/`Sağ` / `Shift+Sol`/`Sağ` |
| Medya editörü: başlangıç / bitiş işareti (In / Out) | `I` / `O` | `I` / `O` |
| Kırpma editörü: seç, oranı kilitle, kaydet | Sürükle, `Shift`, `Return` | Sürükle, `Shift`, `Enter` |

Sürükleme tuşları Ayarlar’dan değiştirilebilir. Metin alanlarındaki normal düzenleme ve yapıştırma kısayolları korunur. Windows’ta tam ekran bir oyun veya video öndeyken ya da Ayarlar → Genel altındaki hariç tutulan uygulama listesinde tanımlı bir program etkinken genel sürükleme çarkları ve `Ctrl+Shift+D` kısayolu geçici olarak duraklatılır.

Tam listeler için [Türkçe kısayol rehberi](https://orkunisitmak.github.io/nashi-app/tr/#shortcuts), [İngilizce kısayol rehberi](https://orkunisitmak.github.io/nashi-app/#shortcuts), [Windows rehberi](windows/README.md) ve [platformlar arası kısayol haritasına](docs/DESKTOP-PARITY.md) bakabilirsin.

## Komut satırı (`nashi-cli`)

`nashi-cli`, aynı Swift paketindeki bağımsız komut satırı aracıdır. Ortak motor AppKit kullandığı için yalnızca macOS'ta derlenir ve çalışır. `swift build --product nashi-cli` komutuyla derlenir ve `.build/debug/nashi-cli` yoluna yazılır. Önce bir kez `scripts/setup-exiftool.sh` çalıştır: görsel meta veri araçları ve meta veriyi koruyan görsel dönüşümler ExifTool gerektirir.

Desteklenen alt komutlar: `convert`, `tool`, `inspect`, `hash`, `catalog`, `capabilities` ve `dependencies`.

Diskten dosya okumadan bir formatın desteklediği hedefleri ve araçları sorgula (`--multiple` çoklu dosya seçimindeki araçları verir; `catalog` tüm matrisi döker):

```sh
.build/debug/nashi-cli capabilities .JPEG
.build/debug/nashi-cli capabilities png --multiple
```

JSON seçenekleriyle dosya dönüştür veya bir araç çalıştır (`--json`, çıktı yollarını JSON dizisi olarak yazar):

```sh
.build/debug/nashi-cli convert jpg photo.png --options '{"outputDirectory":"./out","quality":0.85}' --json
.build/debug/nashi-cli tool removeMetadata photo.jpg --options '{"outputDirectory":"./out","imageMetadata":{"removeAll":true}}'
```

Medya/görsel/PDF bilgilerini incele, sağlama toplamı dosyalarını doğrula veya algılanan harici araçları kontrol et:

```sh
.build/debug/nashi-cli inspect clip.mp4
.build/debug/nashi-cli hash --verify SHA256SUMS
.build/debug/nashi-cli dependencies
```

## Kaynaktan derleme ve testler

### macOS

Apple Silicon, macOS 13+ ve Xcode / Swift 6 gerekir. (Ayrıca bkz. [İngilizce derleme bölümü](README.md#build).)

```sh
scripts/setup-exiftool.sh
swift build --product Nashi
swift build --product nashi-cli
scripts/build-app.sh release
```

`scripts/build-app.sh release` komutu açık sürüm paketini `build/Nashi.app` konumuna oluşturur. Büyük medya ve Office çalışma zamanları pakete eklenmez; uygulamanın kurulum ekranından indirilir. Kendi yoksayılan imzalama profilini (`Configuration/Signing.plist`) sağlamadığın sürece kaynak derlemeleri ad-hoc imza kullanır. Özel imzalama anahtarları hiçbir zaman dağıtılmaz.

### Windows

.NET 10 SDK gerekir.

```sh
dotnet publish windows/Nashi.Windows -c Release -o build/windows/Nashi
```

Windows derleme ve doğrulama ayrıntıları için [windows/README.md](windows/README.md) dosyasına bakabilirsin.

### Testleri çalıştırma

```sh
# macOS Swift test paketi (veya belirli bir test hedefini filtreleyerek)
swift test
swift test --filter NashiUpdatesTests

# Swift kataloğu ile paylaşılan JSON kataloğunun uyumunu doğrula
python3 scripts/check-feature-parity.py

# Windows çekirdek motor ve güvenlik testleri
dotnet run --project windows/Nashi.Verify -c Release
```

Windows yerel masaüstü duman testleri (`Nashi --smoke-test`) ve doğrulama kapsamı için [windows/FEATURE-PARITY.md](windows/FEATURE-PARITY.md#commands-and-evidence) belgesine bakabilirsin.

## Gizlilik ve güncellemeler

- Dosya dönüştürme ve düzenleme yerelde çalışır; orijinal dosyalar korunur.
- Web indirmeleri seçtiğin medya sitesine bağlanır.
- Analitik, bulut hesabı veya tarayıcı çerezi aktarma yoktur.
- Resmi sürümler, GitHub hesabı veya token gerektirmeden bu açık depo üzerinden güncellenir.
- macOS imzalı Sparkle beslemesini ve arşivi; Windows ise bildirim dosyasını, arşiv özetini, sürümü ve imzayı doğruladıktan sonra uygulamayı günceller.
- Etkin işlemler tamamlanmadan veya iptal edilmeden uygulama güncelleme için kapanmaz. Taşınabilir Windows güncellemeleri eski klasörü geri alınabilir yedek olarak saklar.
- Güvenlik açığı bildirimi için [SECURITY.md](SECURITY.md) dosyasındaki adımları izle.

## Katkıda bulunma

Pull request açmadan önce [CONTRIBUTING.md](CONTRIBUTING.md) kılavuzunu incele.

- Hata düzeltmeleri, çeviriler, dokümantasyon ve testler doğrudan pull request olarak açılabilir.
- Yeni özellikler veya arayüz/davranış değişiklikleri için önce öneriyi açıklayan bir issue aç.
- Yeniden dağıtılabilir, sentetik test dosyaları kullan; kişisel belgeler, kimlik bilgileri veya Tangerine’e ait özel kod, binary, görsel ya da ekran görüntüsü gönderme.

## Lisans ve bildirimler

- Nashi’nin özgün kaynak kodu [MIT Lisansı](LICENSE) ile lisanslanmıştır.
- Nashi, Tangerine ve LEAP STUDIO’dan bağımsızdır; herhangi bir bağlantısı yoktur. Satın alma akışı veya referans uygulama hesabı gerektirmez.
- Paketlenen kütüphaneler ve dış çalışma zamanı araçları kendi lisanslarına tabidir:
  - [macOS üçüncü taraf bildirimleri](Resources/THIRD-PARTY-NOTICES.txt)
  - [Windows üçüncü taraf bildirimleri](windows/THIRD-PARTY-NOTICES.txt)
  - [Çalışma zamanı sürümleri, doğrulama özetleri ve lisanslar](docs/dependencies.md)
