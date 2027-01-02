import XCTest
@testable import NashiCore

final class WebTranscriptTests:XCTestCase {
    func testUploadedSubtitlesInTheSpokenLanguageWin() {
        let track=WebTranscript.chooseTrack(language:"en",subtitles:["de","en","live_chat"],automatic:["en-orig","tr","en"])
        XCTAssertEqual(track,.init(language:"en",automatic:false))
    }
    func testRegionalSubtitleMatchesThePrimaryLanguage() {
        XCTAssertEqual(WebTranscript.chooseTrack(language:"en",subtitles:["en-GB","fr"],automatic:[]),.init(language:"en-GB",automatic:false))
    }
    func testOriginalAudioCaptionsBeatTranslations() {
        let track=WebTranscript.chooseTrack(language:"tr",subtitles:["en"],automatic:["en","tr","tr-orig"])
        XCTAssertEqual(track,.init(language:"tr-orig",automatic:true))
        XCTAssertEqual(WebTranscript.chooseTrack(language:"tr",subtitles:[],automatic:["en","tr"]),.init(language:"tr",automatic:true))
    }
    func testUnknownLanguageFallsBackToOriginalAudioCaptions() {
        XCTAssertEqual(WebTranscript.chooseTrack(language:nil,subtitles:["en","fr"],automatic:["de","ja-orig"]),.init(language:"ja-orig",automatic:true))
        XCTAssertEqual(WebTranscript.chooseTrack(language:nil,subtitles:["es"],automatic:[]),.init(language:"es",automatic:false))
        XCTAssertNil(WebTranscript.chooseTrack(language:nil,subtitles:["en","fr"],automatic:["de"]))
        XCTAssertNil(WebTranscript.chooseTrack(language:"tr",subtitles:["live_chat"],automatic:["en"]))
    }
    func testKnownLanguageNeverFallsBackToAnotherLanguage() throws {
        XCTAssertNil(WebTranscript.chooseTrack(language:"tr",subtitles:["en"],automatic:[]))
        XCTAssertNil(WebTranscript.chooseTrack(language:"tr",subtitles:[],automatic:["en-orig","en"]))
        XCTAssertNil(WebTranscript.chooseTrack(language:"tr",subtitles:["es"],automatic:["en-orig"]))
        let data=Data(#"{"language":"tr","subtitles":{"en":[]},"automatic_captions":{"en-orig":[{"ext":"json3","url":"https://www.youtube.com/a"}]}}"#.utf8)
        XCTAssertNil(try WebTranscript.choose(metadata:data))
    }
    func testLiveStreamsAreRejected() {
        let data=Data(#"{"live_status":"is_live","automatic_captions":{"en-orig":[]}}"#.utf8)
        XCTAssertThrowsError(try WebTranscript.chooseTrack(metadata:data))
    }
    func testJSON3JoinsCuesAndBreaksParagraphsOnPauses() throws {
        let json=#"""
        {"events":[{"tStartMs":0,"dDurationMs":1000},
        {"tStartMs":0,"dDurationMs":2000,"segs":[{"utf8":"Hello"},{"utf8":" world"}]},
        {"tStartMs":2000,"dDurationMs":10,"aAppend":1,"segs":[{"utf8":"\n"}]},
        {"tStartMs":2100,"dDurationMs":1500,"segs":[{"utf8":"it&#39;s  me"}]},
        {"tStartMs":9000,"dDurationMs":1000,"segs":[{"utf8":"Later\nline"}]}]}
        """#
        XCTAssertEqual(try WebTranscript.text(fromJSON3:Data(json.utf8)),"Hello world it's me\n\nLater line")
    }
    func testVTTDropsTimingTagsAndRollingRepeats() {
        let vtt="""
        WEBVTT
        Kind: captions
        Language: en

        00:00:00.000 --> 00:00:02.000 align:start position:0%
        hello<00:00:00.500><c> there</c>

        00:00:02.000 --> 00:00:02.010
        hello there

        00:00:02.010 --> 00:00:04.000
        hello there
        general &amp; friends
        """
        XCTAssertEqual(WebTranscript.text(fromCaptions:vtt),"hello there general & friends")
    }
    func testJSON3DropsRepeatedAndGrowingCues() throws {
        let json=#"""
        {"events":[{"tStartMs":0,"dDurationMs":1000,"segs":[{"utf8":"Hello world"}]},
        {"tStartMs":1000,"dDurationMs":1000,"segs":[{"utf8":"Hello world"}]},
        {"tStartMs":2000,"dDurationMs":1000,"segs":[{"utf8":"Hello world again"}]},
        {"tStartMs":3000,"dDurationMs":1000,"segs":[{"utf8":"and again"}]}]}
        """#
        XCTAssertEqual(try WebTranscript.text(fromJSON3:Data(json.utf8)),"Hello world again and again")
    }
    func testVTTDropsCueIdentifiersAndCommentBlocks() {
        let vtt="""
        WEBVTT

        NOTE written by hand
        over two lines

        STYLE
        ::cue { color: red }

        intro
        00:00:00.000 --> 00:00:01.000
        Merhaba

        2
        00:00:01.000 --> 00:00:02.000
        42
        """
        XCTAssertEqual(WebTranscript.text(fromCaptions:vtt),"Merhaba 42")
    }
    func testVTTMergesCuesThatExtendThePreviousOne() {
        let vtt="WEBVTT\n\n00:00:00.000 --> 00:00:01.000\nHello world\n\n00:00:01.000 --> 00:00:02.000\nHello world again\n\n00:00:02.000 --> 00:00:03.000\nHello there\n"
        XCTAssertEqual(WebTranscript.text(fromCaptions:vtt),"Hello world again Hello there")
    }
    func testSRTSkipsCueNumbersButKeepsSpokenNumbers() {
        let srt="1\r\n00:00:01,000 --> 00:00:02,000\r\nWe counted to\r\n\r\n2\r\n00:00:02,000 --> 00:00:03,000\r\n42\r\n"
        XCTAssertEqual(WebTranscript.text(fromCaptions:srt),"We counted to 42")
    }
    func testOnlyYouTubeVideosOfferATranscript() throws {
        XCTAssertTrue(try XCTUnwrap(WebMediaDragPayload.parse(urls:["https://youtu.be/BaW_jenozKc"])).hasTranscript)
        let image=WebMediaDragPayload.parse(urls:["https://example.com/photo.jpg"])
        XCTAssertNotEqual(image?.hasTranscript,true)
    }
    func testDirectCaptionPrefersJSON3OnYouTubeHostsOnly() throws {
        let files:[[String:Any]]=[["ext":"vtt","url":"https://www.youtube.com/api/timedtext?fmt=vtt"],["ext":"json3","url":"https://evil.example/timedtext"],
                                  ["ext":"json3","url":"https://www.youtube.com/api/timedtext?fmt=json3"]]
        let picked=try XCTUnwrap(WebTranscript.directCaptionURL(files))
        XCTAssertEqual(picked.url.absoluteString,"https://www.youtube.com/api/timedtext?fmt=json3")
        XCTAssertNil(WebTranscript.directCaptionURL([["ext":"json3","url":"http://www.youtube.com/api/timedtext"],["ext":"json3","url":"https://notyoutube.com/x"]]))
    }
    func testMetadataReturnsTheChosenTrackFiles() throws {
        let data=Data(#"{"language":"tr","subtitles":{},"automatic_captions":{"en":[{"ext":"json3","url":"https://www.youtube.com/a"}],"tr-orig":[{"ext":"json3","url":"https://www.youtube.com/b"}]}}"#.utf8)
        let chosen=try XCTUnwrap(WebTranscript.choose(metadata:data))
        XCTAssertEqual(chosen.track,.init(language:"tr-orig",automatic:true))
        XCTAssertEqual(WebTranscript.directCaptionURL(chosen.files)?.url.absoluteString,"https://www.youtube.com/b")
    }
}
