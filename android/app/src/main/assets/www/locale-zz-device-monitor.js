// PhoneBox interface translations for the Device monitor widget. See docs/DEVELOPMENT.md for locale checks.
// Merged deeply into the other packs (check-release.py parses the JSON literal below).
function pbDeviceMonitorMerge(prev, extra) {
  const next = { ...prev };
  for (const [lang, pack] of Object.entries(extra)) {
    const old = next[lang] || {};
    next[lang] = {
      ...old,
      ...(pack.strings && { strings: { ...old.strings, ...pack.strings } }),
      ...(pack.catalog && { catalog: { ...old.catalog, ...pack.catalog } }),
      ...(pack.panel && { panel: { ...old.panel, ...pack.panel } }),
    };
  }
  return next;
}
window.PhoneBoxLocaleData = Object.assign(pbDeviceMonitorMerge(window.PhoneBoxLocaleData || {}, {
  "vi": {
    "catalog": {
      "Device monitor": "Giám sát thiết bị",
      "DevCheck-style live Android hardware monitor: CPU clocks, RAM, storage, battery, network, sensors and system details.": "Giám sát phần cứng Android thời gian thực kiểu DevCheck: xung nhịp CPU, RAM, bộ nhớ, pin, mạng, cảm biến và thông tin hệ thống.",
      "Live Android hardware monitor: CPU, memory, battery, storage, network, sensors and system info.": "Giám sát phần cứng Android trực tiếp: CPU, bộ nhớ, pin, lưu trữ, mạng, cảm biến và hệ thống.",
      "Default tab": "Thẻ mặc định",
      "Refresh every (seconds)": "Cập nhật mỗi (giây)",
      "Title (empty = device model)": "Tiêu đề (để trống = tên thiết bị)",
      "Dashboard": "Tổng quan",
      "Hardware": "Phần cứng",
      "Battery": "Pin",
      "Network": "Mạng",
      "Sensors": "Cảm biến",
      "System": "Hệ thống"
    },
    "panel": {
      "Device monitor": "Giám sát thiết bị",
      "Dashboard": "Tổng quan",
      "Hardware": "Phần cứng",
      "Battery": "Pin",
      "Network": "Mạng",
      "Sensors": "Cảm biến",
      "System": "Hệ thống",
      "CPU": "CPU",
      "Memory": "Bộ nhớ RAM",
      "Storage": "Lưu trữ",
      "Traffic": "Lưu lượng",
      "Uptime": "Thời gian chạy",
      "Cached": "Bộ nhớ đệm",
      "Swap": "Swap",
      "free": "trống",
      "GB": "GB",
      "MB": "MB",
      "{n} cores": "{n} nhân",
      "{n} hardware sensors": "{n} cảm biến phần cứng",
      "Processor": "Bộ xử lý",
      "SoC / Hardware": "SoC / Phần cứng",
      "CPU model": "Mẫu CPU",
      "Architecture": "Kiến trúc",
      "Cores": "Số nhân",
      "Clock range": "Dải xung nhịp",
      "Governor": "Bộ điều phối",
      "Cache": "Bộ nhớ đệm L2/L3",
      "Load average": "Tải trung bình",
      "Graphics": "Đồ họa",
      "GPU renderer": "Bộ dựng GPU",
      "GPU vendor": "Hãng GPU",
      "Display": "Màn hình",
      "Resolution": "Độ phân giải",
      "Logical size": "Kích thước logic",
      "Density": "Mật độ điểm ảnh",
      "Refresh rate": "Tần số quét",
      "Screen size": "Kích thước màn hình",
      "Memory & storage": "Bộ nhớ & lưu trữ",
      "Total RAM": "Tổng RAM",
      "Used RAM": "RAM đã dùng",
      "Available RAM": "RAM khả dụng",
      "Buffers / Cached": "Đệm / Cache",
      "Internal storage": "Bộ nhớ trong",
      "Battery details": "Chi tiết pin",
      "Status": "Trạng thái",
      "Power source": "Nguồn điện",
      "Health": "Tình trạng",
      "Temperature": "Nhiệt độ",
      "Voltage": "Điện áp",
      "Current": "Dòng điện",
      "Power": "Công suất",
      "Charge counter": "Dung lượng tích trữ",
      "Technology": "Công nghệ",
      "Thermal": "Nhiệt độ hệ thống",
      "Thermal status": "Trạng thái nhiệt",
      "Charging": "Đang sạc",
      "Discharging": "Đang xả pin",
      "Full": "Đã đầy",
      "Not charging": "Không sạc",
      "Unknown": "Không rõ",
      "Good": "Tốt",
      "Overheat": "Quá nhiệt",
      "Dead": "Hỏng",
      "Over voltage": "Quá áp",
      "Cold": "Lạnh",
      "AC": "Nguồn AC",
      "Wireless": "Không dây",
      "Normal": "Bình thường",
      "Warm": "Ấm",
      "Moderate": "Trung bình",
      "Hot": "Nóng",
      "Critical": "Nguy hiểm",
      "Connection": "Kết nối",
      "Connected": "Đã kết nối",
      "Disconnected": "Ngắt kết nối",
      "Type": "Loại",
      "PhoneBox link": "Liên kết PhoneBox",
      "Local IP": "IP nội bộ",
      "Data transfer": "Truyền dữ liệu",
      "Download speed": "Tốc độ tải xuống",
      "Upload speed": "Tốc độ tải lên",
      "Total received": "Tổng đã nhận",
      "Total sent": "Tổng đã gửi",
      "Cellular": "Di động",
      "Ethernet": "Ethernet",
      "Other": "Khác",
      "Offline": "Ngoại tuyến",
      "No sensors reported": "Không phát hiện cảm biến",
      "Sensor": "Cảm biến",
      "Range": "Phạm vi",
      "Accelerometer": "Gia tốc kế",
      "Magnetometer": "Từ kế",
      "Gyroscope": "Con quay hồi chuyển",
      "Light": "Ánh sáng",
      "Barometer": "Áp suất kế",
      "Proximity": "Tiệm cận",
      "Gravity": "Trọng lực",
      "Linear acceleration": "Gia tốc tuyến tính",
      "Rotation vector": "Vector xoay",
      "Humidity": "Độ ẩm",
      "Ambient temperature": "Nhiệt độ môi trường",
      "Game rotation": "Xoay trò chơi",
      "Step detector": "Phát hiện bước chân",
      "Step counter": "Đếm bước chân",
      "Significant motion": "Chuyển động đáng kể",
      "Geomagnetic rotation": "Xoay địa từ",
      "Vendor sensor": "Cảm biến hãng",
      "Device": "Thiết bị",
      "Model": "Kiểu máy",
      "Manufacturer": "Nhà sản xuất",
      "Brand": "Thương hiệu",
      "Product": "Sản phẩm",
      "Board": "Bo mạch",
      "Security patch": "Bản vá bảo mật",
      "Build": "Bản dựng",
      "Kernel": "Nhân hệ điều hành",
      "Runtime": "Thời gian hoạt động",
      "Awake": "Thời gian thức",
      "Deep sleep": "Ngủ sâu",
      "Close": "Đóng",
      "Expand": "Mở rộng",
      "Preview": "Xem trước"
    }
  },
  "tr": {
    "catalog": {
      "Device monitor": "Cihaz monitörü",
      "DevCheck-style live Android hardware monitor: CPU clocks, RAM, storage, battery, network, sensors and system details.": "DevCheck tarzı canlı Android donanım monitörü: CPU saatleri, RAM, depolama, pil, ağ, sensörler ve sistem ayrıntıları.",
      "Live Android hardware monitor: CPU, memory, battery, storage, network, sensors and system info.": "Canlı Android donanım monitörü: CPU, bellek, pil, depolama, ağ, sensörler ve sistem bilgileri.",
      "Default tab": "Varsayılan sekme",
      "Refresh every (seconds)": "Yenileme aralığı (saniye)",
      "Title (empty = device model)": "Başlık (boş = cihaz modeli)",
      "Dashboard": "Pano",
      "Hardware": "Donanım",
      "Battery": "Pil",
      "Network": "Ağ",
      "Sensors": "Sensörler",
      "System": "Sistem"
    },
    "panel": {
      "Device monitor": "Cihaz monitörü",
      "Dashboard": "Pano",
      "Hardware": "Donanım",
      "Battery": "Pil",
      "Network": "Ağ",
      "Sensors": "Sensörler",
      "System": "Sistem"
    }
  },
  "de": {
    "catalog": {
      "Device monitor": "Gerätemonitor",
      "DevCheck-style live Android hardware monitor: CPU clocks, RAM, storage, battery, network, sensors and system details.": "Live-Android-Hardwaremonitor im DevCheck-Stil: CPU-Takte, RAM, Speicher, Akku, Netzwerk, Sensoren und Systemdetails.",
      "Live Android hardware monitor: CPU, memory, battery, storage, network, sensors and system info.": "Live-Android-Hardwaremonitor: CPU, Arbeitsspeicher, Akku, Speicher, Netzwerk, Sensoren und Systeminfos.",
      "Default tab": "Standard-Tab",
      "Refresh every (seconds)": "Aktualisieren alle (Sekunden)",
      "Title (empty = device model)": "Titel (leer = Gerätemodell)",
      "Dashboard": "Übersicht",
      "Hardware": "Hardware",
      "Battery": "Akku",
      "Network": "Netzwerk",
      "Sensors": "Sensoren",
      "System": "System"
    },
    "panel": {
      "Device monitor": "Gerätemonitor",
      "Dashboard": "Übersicht",
      "Hardware": "Hardware",
      "Battery": "Akku",
      "Network": "Netzwerk",
      "Sensors": "Sensoren",
      "System": "System"
    }
  },
  "fr": {
    "catalog": {
      "Device monitor": "Moniteur de l’appareil",
      "DevCheck-style live Android hardware monitor: CPU clocks, RAM, storage, battery, network, sensors and system details.": "Moniteur matériel Android en direct façon DevCheck : fréquences CPU, RAM, stockage, batterie, réseau, capteurs et système.",
      "Live Android hardware monitor: CPU, memory, battery, storage, network, sensors and system info.": "Moniteur matériel Android en direct : CPU, mémoire, batterie, stockage, réseau, capteurs et système.",
      "Default tab": "Onglet par défaut",
      "Refresh every (seconds)": "Actualiser toutes les (secondes)",
      "Title (empty = device model)": "Titre (vide = modèle de l’appareil)",
      "Dashboard": "Tableau de bord",
      "Hardware": "Matériel",
      "Battery": "Batterie",
      "Network": "Réseau",
      "Sensors": "Capteurs",
      "System": "Système"
    },
    "panel": {
      "Device monitor": "Moniteur de l’appareil",
      "Dashboard": "Tableau de bord",
      "Hardware": "Matériel",
      "Battery": "Batterie",
      "Network": "Réseau",
      "Sensors": "Capteurs",
      "System": "Système"
    }
  },
  "es": {
    "catalog": {
      "Device monitor": "Monitor del dispositivo",
      "DevCheck-style live Android hardware monitor: CPU clocks, RAM, storage, battery, network, sensors and system details.": "Monitor de hardware Android en vivo estilo DevCheck: frecuencias de CPU, RAM, almacenamiento, batería, red, sensores y sistema.",
      "Live Android hardware monitor: CPU, memory, battery, storage, network, sensors and system info.": "Monitor de hardware Android en vivo: CPU, memoria, batería, almacenamiento, red, sensores y sistema.",
      "Default tab": "Pestaña predeterminada",
      "Refresh every (seconds)": "Actualizar cada (segundos)",
      "Title (empty = device model)": "Título (vacío = modelo del dispositivo)",
      "Dashboard": "Panel",
      "Hardware": "Hardware",
      "Battery": "Batería",
      "Network": "Red",
      "Sensors": "Sensores",
      "System": "Sistema"
    },
    "panel": {
      "Device monitor": "Monitor del dispositivo",
      "Dashboard": "Panel",
      "Hardware": "Hardware",
      "Battery": "Batería",
      "Network": "Red",
      "Sensors": "Sensores",
      "System": "Sistema"
    }
  },
  "it": {
    "catalog": {
      "Device monitor": "Monitor dispositivo",
      "DevCheck-style live Android hardware monitor: CPU clocks, RAM, storage, battery, network, sensors and system details.": "Monitor hardware Android in tempo reale in stile DevCheck: frequenze CPU, RAM, archiviazione, batteria, rete, sensori e sistema.",
      "Live Android hardware monitor: CPU, memory, battery, storage, network, sensors and system info.": "Monitor hardware Android in tempo reale: CPU, memoria, batteria, archiviazione, rete, sensori e sistema.",
      "Default tab": "Scheda predefinita",
      "Refresh every (seconds)": "Aggiorna ogni (secondi)",
      "Title (empty = device model)": "Titolo (vuoto = modello dispositivo)",
      "Dashboard": "Panoramica",
      "Hardware": "Hardware",
      "Battery": "Batteria",
      "Network": "Rete",
      "Sensors": "Sensori",
      "System": "Sistema"
    },
    "panel": {
      "Device monitor": "Monitor dispositivo",
      "Dashboard": "Panoramica",
      "Hardware": "Hardware",
      "Battery": "Batteria",
      "Network": "Rete",
      "Sensors": "Sensori",
      "System": "Sistema"
    }
  },
  "pt": {
    "catalog": {
      "Device monitor": "Monitor do dispositivo",
      "DevCheck-style live Android hardware monitor: CPU clocks, RAM, storage, battery, network, sensors and system details.": "Monitor de hardware Android em tempo real ao estilo DevCheck: frequências de CPU, RAM, armazenamento, bateria, rede, sensores e sistema.",
      "Live Android hardware monitor: CPU, memory, battery, storage, network, sensors and system info.": "Monitor de hardware Android em tempo real: CPU, memória, bateria, armazenamento, rede, sensores e sistema.",
      "Default tab": "Separador predefinido",
      "Refresh every (seconds)": "Atualizar a cada (segundos)",
      "Title (empty = device model)": "Título (vazio = modelo do dispositivo)",
      "Dashboard": "Painel",
      "Hardware": "Hardware",
      "Battery": "Bateria",
      "Network": "Rede",
      "Sensors": "Sensores",
      "System": "Sistema"
    },
    "panel": {
      "Device monitor": "Monitor do dispositivo",
      "Dashboard": "Painel",
      "Hardware": "Hardware",
      "Battery": "Bateria",
      "Network": "Rede",
      "Sensors": "Sensores",
      "System": "Sistema"
    }
  },
  "pt-BR": {
    "catalog": {
      "Device monitor": "Monitor do dispositivo",
      "DevCheck-style live Android hardware monitor: CPU clocks, RAM, storage, battery, network, sensors and system details.": "Monitor de hardware Android em tempo real estilo DevCheck: clocks da CPU, RAM, armazenamento, bateria, rede, sensores e sistema.",
      "Live Android hardware monitor: CPU, memory, battery, storage, network, sensors and system info.": "Monitor de hardware Android em tempo real: CPU, memória, bateria, armazenamento, rede, sensores e sistema.",
      "Default tab": "Aba padrão",
      "Refresh every (seconds)": "Atualizar a cada (segundos)",
      "Title (empty = device model)": "Título (vazio = modelo do dispositivo)",
      "Dashboard": "Painel",
      "Hardware": "Hardware",
      "Battery": "Bateria",
      "Network": "Rede",
      "Sensors": "Sensores",
      "System": "Sistema"
    },
    "panel": {
      "Device monitor": "Monitor do dispositivo",
      "Dashboard": "Painel",
      "Hardware": "Hardware",
      "Battery": "Bateria",
      "Network": "Rede",
      "Sensors": "Sensores",
      "System": "Sistema"
    }
  },
  "ro": {
    "catalog": {
      "Device monitor": "Monitor dispozitiv",
      "DevCheck-style live Android hardware monitor: CPU clocks, RAM, storage, battery, network, sensors and system details.": "Monitor hardware Android în timp real în stil DevCheck: frecvențe CPU, RAM, stocare, baterie, rețea, senzori și sistem.",
      "Live Android hardware monitor: CPU, memory, battery, storage, network, sensors and system info.": "Monitor hardware Android în timp real: CPU, memorie, baterie, stocare, rețea, senzori și sistem.",
      "Default tab": "Filă implicită",
      "Refresh every (seconds)": "Actualizează la fiecare (secunde)",
      "Title (empty = device model)": "Titlu (gol = modelul dispozitivului)",
      "Dashboard": "Tablou de bord",
      "Hardware": "Hardware",
      "Battery": "Baterie",
      "Network": "Rețea",
      "Sensors": "Senzori",
      "System": "Sistem"
    },
    "panel": {
      "Device monitor": "Monitor dispozitiv",
      "Dashboard": "Tablou de bord",
      "Hardware": "Hardware",
      "Battery": "Baterie",
      "Network": "Rețea",
      "Sensors": "Senzori",
      "System": "Sistem"
    }
  },
  "nl": {
    "catalog": {
      "Device monitor": "Apparaatmonitor",
      "DevCheck-style live Android hardware monitor: CPU clocks, RAM, storage, battery, network, sensors and system details.": "Live Android-hardwaremonitor in DevCheck-stijl: CPU-kloksnelheden, RAM, opslag, batterij, netwerk, sensoren en systeemdetails.",
      "Live Android hardware monitor: CPU, memory, battery, storage, network, sensors and system info.": "Live Android-hardwaremonitor: CPU, geheugen, batterij, opslag, netwerk, sensoren en systeeminfo.",
      "Default tab": "Standaardtabblad",
      "Refresh every (seconds)": "Vernieuwen elke (seconden)",
      "Title (empty = device model)": "Titel (leeg = apparaatmodel)",
      "Dashboard": "Dashboard",
      "Hardware": "Hardware",
      "Battery": "Batterij",
      "Network": "Netwerk",
      "Sensors": "Sensoren",
      "System": "Systeem"
    },
    "panel": {
      "Device monitor": "Apparaatmonitor",
      "Dashboard": "Dashboard",
      "Hardware": "Hardware",
      "Battery": "Batterij",
      "Network": "Netwerk",
      "Sensors": "Sensoren",
      "System": "Systeem"
    }
  },
  "pl": {
    "catalog": {
      "Device monitor": "Monitor urządzenia",
      "DevCheck-style live Android hardware monitor: CPU clocks, RAM, storage, battery, network, sensors and system details.": "Monitor sprzętu Android na żywo w stylu DevCheck: taktowania CPU, RAM, pamięć masowa, bateria, sieć, czujniki i system.",
      "Live Android hardware monitor: CPU, memory, battery, storage, network, sensors and system info.": "Monitor sprzętu Android na żywo: CPU, pamięć, bateria, pamięć masowa, sieć, czujniki i system.",
      "Default tab": "Domyślna karta",
      "Refresh every (seconds)": "Odświeżaj co (sekundy)",
      "Title (empty = device model)": "Tytuł (puste = model urządzenia)",
      "Dashboard": "Pulpit",
      "Hardware": "Sprzęt",
      "Battery": "Bateria",
      "Network": "Sieć",
      "Sensors": "Czujniki",
      "System": "System"
    },
    "panel": {
      "Device monitor": "Monitor urządzenia",
      "Dashboard": "Pulpit",
      "Hardware": "Sprzęt",
      "Battery": "Bateria",
      "Network": "Sieć",
      "Sensors": "Czujniki",
      "System": "System"
    }
  },
  "ru": {
    "catalog": {
      "Device monitor": "Монитор устройства",
      "DevCheck-style live Android hardware monitor: CPU clocks, RAM, storage, battery, network, sensors and system details.": "Монитор железа Android в стиле DevCheck: частоты CPU, ОЗУ, накопитель, батарея, сеть, датчики и система.",
      "Live Android hardware monitor: CPU, memory, battery, storage, network, sensors and system info.": "Монитор железа Android в реальном времени: CPU, память, батарея, накопитель, сеть, датчики и система.",
      "Default tab": "Вкладка по умолчанию",
      "Refresh every (seconds)": "Обновлять каждые (сек.)",
      "Title (empty = device model)": "Заголовок (пусто = модель устройства)",
      "Dashboard": "Сводка",
      "Hardware": "Оборудование",
      "Battery": "Батарея",
      "Network": "Сеть",
      "Sensors": "Датчики",
      "System": "Система"
    },
    "panel": {
      "Device monitor": "Монитор устройства",
      "Dashboard": "Сводка",
      "Hardware": "Оборудование",
      "Battery": "Батарея",
      "Network": "Сеть",
      "Sensors": "Датчики",
      "System": "Система"
    }
  },
  "el": {
    "catalog": {
      "Device monitor": "Εποπτεία συσκευής",
      "DevCheck-style live Android hardware monitor: CPU clocks, RAM, storage, battery, network, sensors and system details.": "Ζωντανή εποπτεία υλικού Android τύπου DevCheck: συχνότητες CPU, RAM, αποθήκευση, μπαταρία, δίκτυο, αισθητήρες και σύστημα.",
      "Live Android hardware monitor: CPU, memory, battery, storage, network, sensors and system info.": "Ζωντανή εποπτεία υλικού Android: CPU, μνήμη, μπαταρία, αποθήκευση, δίκτυο, αισθητήρες και σύστημα.",
      "Default tab": "Προεπιλεγμένη καρτέλα",
      "Refresh every (seconds)": "Ανανέωση κάθε (δευτερόλεπτα)",
      "Title (empty = device model)": "Τίτλος (κενό = μοντέλο συσκευής)",
      "Dashboard": "Πίνακας",
      "Hardware": "Υλικό",
      "Battery": "Μπαταρία",
      "Network": "Δίκτυο",
      "Sensors": "Αισθητήρες",
      "System": "Σύστημα"
    },
    "panel": {
      "Device monitor": "Εποπτεία συσκευής",
      "Dashboard": "Πίνακας",
      "Hardware": "Υλικό",
      "Battery": "Μπαταρία",
      "Network": "Δίκτυο",
      "Sensors": "Αισθητήρες",
      "System": "Σύστημα"
    }
  },
  "zh": {
    "catalog": {
      "Device monitor": "设备监控",
      "DevCheck-style live Android hardware monitor: CPU clocks, RAM, storage, battery, network, sensors and system details.": "DevCheck 风格实时 Android 硬件监控：CPU 频率、内存、存储、电池、网络、传感器与系统信息。",
      "Live Android hardware monitor: CPU, memory, battery, storage, network, sensors and system info.": "实时 Android 硬件监控：CPU、内存、电池、存储、网络、传感器和系统信息。",
      "Default tab": "默认标签页",
      "Refresh every (seconds)": "刷新间隔（秒）",
      "Title (empty = device model)": "标题（留空 = 设备型号）",
      "Dashboard": "概览",
      "Hardware": "硬件",
      "Battery": "电池",
      "Network": "网络",
      "Sensors": "传感器",
      "System": "系统"
    },
    "panel": {
      "Device monitor": "设备监控",
      "Dashboard": "概览",
      "Hardware": "硬件",
      "Battery": "电池",
      "Network": "网络",
      "Sensors": "传感器",
      "System": "系统"
    }
  },
  "zh-Hant": {
    "catalog": {
      "Device monitor": "裝置監控",
      "DevCheck-style live Android hardware monitor: CPU clocks, RAM, storage, battery, network, sensors and system details.": "DevCheck 風格即時 Android 硬體監控：CPU 頻率、記憶體、儲存空間、電池、網路、感測器與系統資訊。",
      "Live Android hardware monitor: CPU, memory, battery, storage, network, sensors and system info.": "即時 Android 硬體監控：CPU、記憶體、電池、儲存空間、網路、感測器與系統資訊。",
      "Default tab": "預設分頁",
      "Refresh every (seconds)": "更新間隔（秒）",
      "Title (empty = device model)": "標題（留空 = 裝置型號）",
      "Dashboard": "總覽",
      "Hardware": "硬體",
      "Battery": "電池",
      "Network": "網路",
      "Sensors": "感測器",
      "System": "系統"
    },
    "panel": {
      "Device monitor": "裝置監控",
      "Dashboard": "總覽",
      "Hardware": "硬體",
      "Battery": "電池",
      "Network": "網路",
      "Sensors": "感測器",
      "System": "系統"
    }
  },
  "ja": {
    "catalog": {
      "Device monitor": "デバイスモニター",
      "DevCheck-style live Android hardware monitor: CPU clocks, RAM, storage, battery, network, sensors and system details.": "DevCheck 風のリアルタイム Android ハードウェアモニター：CPU クロック、RAM、ストレージ、バッテリー、ネットワーク、センサー、システム情報。",
      "Live Android hardware monitor: CPU, memory, battery, storage, network, sensors and system info.": "リアルタイム Android ハードウェアモニター：CPU、メモリ、バッテリー、ストレージ、ネットワーク、センサー、システム情報。",
      "Default tab": "既定のタブ",
      "Refresh every (seconds)": "更新間隔（秒）",
      "Title (empty = device model)": "タイトル（空欄 = デバイス名）",
      "Dashboard": "ダッシュボード",
      "Hardware": "ハードウェア",
      "Battery": "バッテリー",
      "Network": "ネットワーク",
      "Sensors": "センサー",
      "System": "システム"
    },
    "panel": {
      "Device monitor": "デバイスモニター",
      "Dashboard": "ダッシュボード",
      "Hardware": "ハードウェア",
      "Battery": "バッテリー",
      "Network": "ネットワーク",
      "Sensors": "センサー",
      "System": "システム"
    }
  },
  "ko": {
    "catalog": {
      "Device monitor": "기기 모니터",
      "DevCheck-style live Android hardware monitor: CPU clocks, RAM, storage, battery, network, sensors and system details.": "DevCheck 스타일 실시간 Android 하드웨어 모니터: CPU 클럭, RAM, 저장소, 배터리, 네트워크, 센서 및 시스템 정보.",
      "Live Android hardware monitor: CPU, memory, battery, storage, network, sensors and system info.": "실시간 Android 하드웨어 모니터: CPU, 메모리, 배터리, 저장소, 네트워크, 센서 및 시스템 정보.",
      "Default tab": "기본 탭",
      "Refresh every (seconds)": "새로고침 간격(초)",
      "Title (empty = device model)": "제목(비움 = 기기 모델)",
      "Dashboard": "대시보드",
      "Hardware": "하드웨어",
      "Battery": "배터리",
      "Network": "네트워크",
      "Sensors": "센서",
      "System": "시스템"
    },
    "panel": {
      "Device monitor": "기기 모니터",
      "Dashboard": "대시보드",
      "Hardware": "하드웨어",
      "Battery": "배터리",
      "Network": "네트워크",
      "Sensors": "센서",
      "System": "시스템"
    }
  },
  "id": {
    "catalog": {
      "Device monitor": "Monitor perangkat",
      "DevCheck-style live Android hardware monitor: CPU clocks, RAM, storage, battery, network, sensors and system details.": "Monitor perangkat keras Android langsung bergaya DevCheck: frekuensi CPU, RAM, penyimpanan, baterai, jaringan, sensor, dan sistem.",
      "Live Android hardware monitor: CPU, memory, battery, storage, network, sensors and system info.": "Monitor perangkat keras Android langsung: CPU, memori, baterai, penyimpanan, jaringan, sensor, dan info sistem.",
      "Default tab": "Tab default",
      "Refresh every (seconds)": "Segarkan setiap (detik)",
      "Title (empty = device model)": "Judul (kosong = model perangkat)",
      "Dashboard": "Dasbor",
      "Hardware": "Perangkat keras",
      "Battery": "Baterai",
      "Network": "Jaringan",
      "Sensors": "Sensor",
      "System": "Sistem"
    },
    "panel": {
      "Device monitor": "Monitor perangkat",
      "Dashboard": "Dasbor",
      "Hardware": "Perangkat keras",
      "Battery": "Baterai",
      "Network": "Jaringan",
      "Sensors": "Sensor",
      "System": "Sistem"
    }
  },
  "th": {
    "catalog": {
      "Device monitor": "ตัวตรวจสอบอุปกรณ์",
      "DevCheck-style live Android hardware monitor: CPU clocks, RAM, storage, battery, network, sensors and system details.": "ตัวตรวจสอบฮาร์ดแวร์ Android แบบเรียลไทม์สไตล์ DevCheck: ความถี่ CPU, RAM, ที่เก็บข้อมูล, แบตเตอรี่, เครือข่าย, เซ็นเซอร์ และระบบ",
      "Live Android hardware monitor: CPU, memory, battery, storage, network, sensors and system info.": "ตัวตรวจสอบฮาร์ดแวร์ Android แบบเรียลไทม์: CPU, หน่วยความจำ, แบตเตอรี่, ที่เก็บข้อมูล, เครือข่าย, เซ็นเซอร์ และระบบ",
      "Default tab": "แท็บเริ่มต้น",
      "Refresh every (seconds)": "รีเฟรชทุก (วินาที)",
      "Title (empty = device model)": "ชื่อเรื่อง (เว้นว่าง = รุ่นอุปกรณ์)",
      "Dashboard": "แดชบอร์ด",
      "Hardware": "ฮาร์ดแวร์",
      "Battery": "แบตเตอรี่",
      "Network": "เครือข่าย",
      "Sensors": "เซ็นเซอร์",
      "System": "ระบบ"
    },
    "panel": {
      "Device monitor": "ตัวตรวจสอบอุปกรณ์",
      "Dashboard": "แดชบอร์ด",
      "Hardware": "ฮาร์ดแวร์",
      "Battery": "แบตเตอรี่",
      "Network": "เครือข่าย",
      "Sensors": "เซ็นเซอร์",
      "System": "ระบบ"
    }
  },
  "uk": {
    "catalog": {
      "Device monitor": "Монітор пристрою",
      "DevCheck-style live Android hardware monitor: CPU clocks, RAM, storage, battery, network, sensors and system details.": "Монітор апаратури Android у стилі DevCheck: частоти CPU, ОЗП, сховище, батарея, мережа, датчики й система.",
      "Live Android hardware monitor: CPU, memory, battery, storage, network, sensors and system info.": "Монітор апаратури Android наживо: CPU, пам’ять, батарея, сховище, мережа, датчики й система.",
      "Default tab": "Вкладка за замовчуванням",
      "Refresh every (seconds)": "Оновлювати кожні (с)",
      "Title (empty = device model)": "Заголовок (порожньо = модель пристрою)",
      "Dashboard": "Огляд",
      "Hardware": "Апаратура",
      "Battery": "Батарея",
      "Network": "Мережа",
      "Sensors": "Датчики",
      "System": "Система"
    },
    "panel": {
      "Device monitor": "Монітор пристрою",
      "Dashboard": "Огляд",
      "Hardware": "Апаратура",
      "Battery": "Батарея",
      "Network": "Мережа",
      "Sensors": "Датчики",
      "System": "Система"
    }
  },
  "hi": {
    "catalog": {
      "Device monitor": "डिवाइस मॉनिटर",
      "DevCheck-style live Android hardware monitor: CPU clocks, RAM, storage, battery, network, sensors and system details.": "DevCheck शैली का लाइव Android हार्डवेयर मॉनिटर: CPU क्लॉक, RAM, स्टोरेज, बैटरी, नेटवर्क, सेंसर और सिस्टम विवरण।",
      "Live Android hardware monitor: CPU, memory, battery, storage, network, sensors and system info.": "लाइव Android हार्डवेयर मॉनिटर: CPU, मेमोरी, बैटरी, स्टोरेज, नेटवर्क, सेंसर और सिस्टम जानकारी।",
      "Default tab": "डिफ़ॉल्ट टैब",
      "Refresh every (seconds)": "हर (सेकंड) में रीफ़्रेश करें",
      "Title (empty = device model)": "शीर्षक (खाली = डिवाइस मॉडल)",
      "Dashboard": "डैशबोर्ड",
      "Hardware": "हार्डवेयर",
      "Battery": "बैटरी",
      "Network": "नेटवर्क",
      "Sensors": "सेंसर",
      "System": "सिस्टम"
    },
    "panel": {
      "Device monitor": "डिवाइस मॉनिटर",
      "Dashboard": "डैशबोर्ड",
      "Hardware": "हार्डवेयर",
      "Battery": "बैटरी",
      "Network": "नेटवर्क",
      "Sensors": "सेंसर",
      "System": "सिस्टम"
    }
  },
  "cs": {
    "catalog": {
      "Device monitor": "Monitor zařízení",
      "DevCheck-style live Android hardware monitor: CPU clocks, RAM, storage, battery, network, sensors and system details.": "Živý monitor hardwaru Android ve stylu DevCheck: takty CPU, RAM, úložiště, baterie, síť, senzory a systém.",
      "Live Android hardware monitor: CPU, memory, battery, storage, network, sensors and system info.": "Živý monitor hardwaru Android: CPU, paměť, baterie, úložiště, síť, senzory a systémové údaje.",
      "Default tab": "Výchozí karta",
      "Refresh every (seconds)": "Obnovovat každých (sekund)",
      "Title (empty = device model)": "Název (prázdné = model zařízení)",
      "Dashboard": "Přehled",
      "Hardware": "Hardware",
      "Battery": "Baterie",
      "Network": "Síť",
      "Sensors": "Senzory",
      "System": "Systém"
    },
    "panel": {
      "Device monitor": "Monitor zařízení",
      "Dashboard": "Přehled",
      "Hardware": "Hardware",
      "Battery": "Baterie",
      "Network": "Síť",
      "Sensors": "Senzory",
      "System": "Systém"
    }
  },
  "ar": {
    "catalog": {
      "Device monitor": "مراقب الجهاز",
      "DevCheck-style live Android hardware monitor: CPU clocks, RAM, storage, battery, network, sensors and system details.": "مراقب عتاد Android مباشر بأسلوب DevCheck: ترددات المعالج والذاكرة والتخزين والبطارية والشبكة والمستشعرات والنظام.",
      "Live Android hardware monitor: CPU, memory, battery, storage, network, sensors and system info.": "مراقب عتاد Android مباشر: المعالج والذاكرة والبطارية والتخزين والشبكة والمستشعرات ومعلومات النظام.",
      "Default tab": "علامة التبويب الافتراضية",
      "Refresh every (seconds)": "التحديث كل (ثوانٍ)",
      "Title (empty = device model)": "العنوان (فارغ = طراز الجهاز)",
      "Dashboard": "لوحة المعلومات",
      "Hardware": "العتاد",
      "Battery": "البطارية",
      "Network": "الشبكة",
      "Sensors": "المستشعرات",
      "System": "النظام"
    },
    "panel": {
      "Device monitor": "مراقب الجهاز",
      "Dashboard": "لوحة المعلومات",
      "Hardware": "العتاد",
      "Battery": "البطارية",
      "Network": "الشبكة",
      "Sensors": "المستشعرات",
      "System": "النظام"
    }
  }
}));
