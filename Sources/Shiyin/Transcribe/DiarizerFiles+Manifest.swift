// 由 scripts/dev/make-diarizer-manifest.py 產生，不要手動改（design §132.3）

extension DiarizerFiles {
    /// FluidInference/speaker-diarization-coreml 的固定版本（同 FluidAudio 的 Repo.diarizer.revision）
    static let revision = "df2625ac79a7ac6b65ad868fee6d80f320da4232"

    /// 拾音用到的檔：路徑（相對於模型資料夾）、大小、SHA-256
    static let manifest: [File] = [
        File(path: "Embedding.mlmodelc/analytics/coremldata.bin", size: 243, sha256: "8d6706436639b53830b4dbe8aaf9c9a843f7f582d63e16f3cb8bb7c6ccd58682"),
        File(path: "Embedding.mlmodelc/coremldata.bin", size: 704, sha256: "4a705bac27d151d9642f37609296042a15602a42253039e0921dc9e75da7e004"),
        File(path: "Embedding.mlmodelc/metadata.json", size: 2818, sha256: "1854371eb6b438fb8aeac96afb45c999af7902581c06afdfcd7ff3cb1ce66be5"),
        File(path: "Embedding.mlmodelc/model.mil", size: 78432, sha256: "22fa958aef72a561c21f874a07cbdcd30fdf40ee961c0bc2fb67c119273b46d3"),
        File(path: "Embedding.mlmodelc/weights/weight.bin", size: 13412288, sha256: "99356b2985b8d43880a657024d941d450b38820451ccff903f76ed4e52d1868b"),
        File(path: "FBank.mlmodelc/analytics/coremldata.bin", size: 243, sha256: "0e8bd3a8b82ac123580989f490e4d9245127c535857630b543311268accc3f0a"),
        File(path: "FBank.mlmodelc/coremldata.bin", size: 853, sha256: "57ac436bb0671cbb5527a339134d695f752eb77f7a18966b93c6835335595759"),
        File(path: "FBank.mlmodelc/metadata.json", size: 3409, sha256: "2623785f5d186893b82d01e84aa33a7704ef763c3309e02055f22dc9d871ce9a"),
        File(path: "FBank.mlmodelc/model.mil", size: 15667, sha256: "27aaeb21569e81bdbe2eef87789f50a37cfea800039bd134448a9417de2f30ed"),
        File(path: "FBank.mlmodelc/weights/weight.bin", size: 1776896, sha256: "9e83fdd3ea78064b078069e4d9141603c61c47a27fd19e7e3142ff7476f8db36"),
        File(path: "PldaRho.mlmodelc/analytics/coremldata.bin", size: 243, sha256: "8940ea6044dbcbefa22da8cc41e0b485e1fb5ed89aecaf37c6e0c483a97ddcd7"),
        File(path: "PldaRho.mlmodelc/coremldata.bin", size: 763, sha256: "4d9741477f721c79b09fcdfe455110c4b7d4272e2de3496bf1729d966d3ee418"),
        File(path: "PldaRho.mlmodelc/metadata.json", size: 2749, sha256: "b314cf25a93e46b4076883a6f5a2f8848b73c3851bd9d36074d067f35a1c7945"),
        File(path: "PldaRho.mlmodelc/model.mil", size: 7613, sha256: "83aee2e5310d19b5f202aea97d07a0e12102556d1b32ef3ed08b36f7f9725041"),
        File(path: "PldaRho.mlmodelc/weights/weight.bin", size: 200192, sha256: "80f7d229202636d372428c90596f11a91545f07da77259f07153aaf225914a36"),
        File(path: "Segmentation.mlmodelc/analytics/coremldata.bin", size: 243, sha256: "64265f8e7ad41a5f68d630c15288c2499cca5892ad49e20096819cdeac004cdb"),
        File(path: "Segmentation.mlmodelc/coremldata.bin", size: 812, sha256: "ea51481b8bd3e496ad3cf16f066ddaa37f20e8772eaac76b3393c28de20e06bc"),
        File(path: "Segmentation.mlmodelc/metadata.json", size: 3410, sha256: "88dbf0b07208fe142e1729c2b4c974ad3599fcb2ae5d5f18fce782b225384124"),
        File(path: "Segmentation.mlmodelc/model.mil", size: 43063, sha256: "d37e4ce30b406a6b34f765f769b9baed3178cc0c2b2e299c641daa43a052dd3f"),
        File(path: "Segmentation.mlmodelc/weights/weight.bin", size: 5959360, sha256: "c3189a64946c75bc24fcb98afe89ad78c52bdbadfdf65e857fb1b81e2cc9fbb2"),
        File(path: "config.json", size: 2, sha256: "44136fa355b3678a1146ad16f7e8649e94fb4fc21fe77e8310c060f61caaff8a"),
        File(path: "plda-parameters.json", size: 89416, sha256: "38ee28d4269c076cef254ee760bbd811f0738a92e0f01f9699ad372828c5de8f"),
        File(path: "provenance.json", size: 10048, sha256: "0353430db062715c411ba32e66cb435b9caee2662bccdb298f9e5d1bae760872"),
        File(path: "pyannote_segmentation.mlmodelc/analytics/coremldata.bin", size: 243, sha256: "b379db0541b35344a34bb7540783ae704c11599bbed5aa8bbbda11c20ad215ee"),
        File(path: "pyannote_segmentation.mlmodelc/coremldata.bin", size: 316, sha256: "4a450ea1b053b9eb7eef0cab6971018076600840c7e246d064e7c5387f456c98"),
        File(path: "pyannote_segmentation.mlmodelc/metadata.json", size: 1763, sha256: "44e1fa36d6abafacf688beccad99f7569394248d8bb41545829997c67668c08c"),
        File(path: "pyannote_segmentation.mlmodelc/model.mil", size: 29490, sha256: "97f2dec6f83e80bf4247b98e13c2dde19f92c05820ef08068bbf554488d70bdd"),
        File(path: "pyannote_segmentation.mlmodelc/weights/weight.bin", size: 5734720, sha256: "0266f4ad4d843ecf31ef9220ad6b80616b3ec64a4404b64f3ea0371554e236ec"),
        File(path: "wespeaker_v2.mlmodelc/analytics/coremldata.bin", size: 243, sha256: "d2b1fcde6121aea3ff0e14c1dc50d09dacb0314a2e89156353c31804230a422f"),
        File(path: "wespeaker_v2.mlmodelc/coremldata.bin", size: 359, sha256: "6feb2472a71fa9d8a84020c85206138a4f6261c565c9884bf518d59dd5838da7"),
        File(path: "wespeaker_v2.mlmodelc/metadata.json", size: 2738, sha256: "ddc4858b4051254098015cd0b97080149839d697faf7b036f933190e70b26758"),
        File(path: "wespeaker_v2.mlmodelc/model.mil", size: 706900, sha256: "2850f775d6ba659f01f616fed77ce6a45a25de3eb7e4bf3a4b07b658be4e13dd"),
        File(path: "wespeaker_v2.mlmodelc/weights/weight.bin", size: 7243904, sha256: "34004f6798d35cad7071e2fdc67e63faaa782f53697e1cb49bcb452cf81ae151"),
        File(path: "xvector-transform.json", size: 177499, sha256: "f7cd5cc16e63e2d89db052a23018ecfc47a311998ed1e9e39838fbac65048688"),
    ]
}
