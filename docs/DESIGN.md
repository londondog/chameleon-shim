# Design: replacing Chameleon in Hemolink

## Summary

The Hemolink MacLab pipeline in Medcon Interface Server needs **iNTERFACEWARE Chameleon** for one step only: turning
the HL7 text into XML. The .NET wrapper `CHM_CSHARP.dll` ships with Interface Server, but the native engine
`CHM_LIB3.dll` often isn't installed, and the product is discontinued. Interface Server uses a very small part of the
wrapper. So `CHM_CSHARP.dll` can be replaced with a pure C# assembly that has the same identity, parses the Mac-Lab HL7
itself, and returns the XML Interface Server expects.

## The call chain

Taken from the dispatcher's exception stack trace:

```
HemolinkInboundInterfaceFacade.ProcessHemolinkFile
 └ ModalityBase.PreProcessing → ExecutePreProcessing
    └ HemodynamicMacLabConvertor.ModalityToDataConvert          (vmd "HL7ToXMLMacLab.vmd")
       ├ ConvertDoc
       │  ├ HL7Wrapper.ConvertHL72XML(vmd, hl7)                 ← the only Chameleon use
       │  │    MLLP framing stripped, CRLF → CR
       │  │    using (var e = new DynamicEngine()) { e.Load(vmd); xml = e.TranslateMessageToXml(hl7); }
       │  │    catch ChameleonException → "ChameleonException: …"   catch Exception → "General Exception: …"
       │  └ PostProcessResult(xml)  → <MacLabCathDataInput>       (reads the contract below)
       ├ UniteSameHemoCondition   (merges conditions that share a name)
       ├ MacLabConvert            (C#; the MacLab.xquery file only has to exist, it isn't executed)
       └ UpdateDocFormDictionary  (Custom_Fields via DictionaryRepositoryMacLab.xml)
```

## The API surface Interface Server uses

| Member | Used as |
|---|---|
| `iNTERFACEWARE.Chameleon.DynamicEngine` (: `Engine`, `IDisposable`) | `new DynamicEngine()`, `using` |
| `Engine.Load(string mappingFile)` | receives the full path to `HL7ToXMLMacLab.vmd` |
| `Engine.TranslateMessageToXml(string flatwire) : string` | HL7 in (CR-separated, no MLLP), XML out |
| `Engine.Dispose()` | |
| `iNTERFACEWARE.Chameleon.ChameleonException` (: `ApplicationException`) | caught, and `.Message` used |

Nothing else in the original API is implemented.

**Assembly identity:** `CHM_CSHARP, Version=1.0.0.113, Culture=neutral, PublicKeyToken=1f86c89b8169e57b`.
`InterfaceServer.Runtime` (x86) references it by that full name, so the build uses the original **public key** and is
**delay-signed** (see the README for why it isn't public-signed).

### Why not a native `CHM_LIB3.dll`?

The alternative is a native x86 `CHM_LIB3.dll` that exports the stdcall functions the wrapper P/Invokes
(`CHMengineCreate`, `CHMengineAddRef`, `CHMengineRelease`, `CHMengineLoad`,
`CHMengineTranslateMessageToHl7StandardXml`, `CHMerrorGetDescription`, …) and returns ANSI `char*`. That would be
harder to build and would gain nothing.

## The XML contract

This is what `PostProcessResult` reads:

```xml
<Chameleon_Import>
  <ORUR01>
    <PatientData>                                   <!-- PID; copied verbatim -->
      <PatientData.PID_SetID/> <PatientData.PatientExternalID1/> … <PatientData.PatientInternalID1/> …
      <PatientData.PatientFamilyName/> <PatientData.PatientGivenName/> <PatientData.DateTimeofBirth/> <PatientData.Sex/> …
    </PatientData>
    <ORUR01.ObservetionGroup>                       <!-- sic "Observetion"; one per OBR -->
      <ObservationGroup>                            <!-- OBR -->
        <ObservationGroup.IndexOfOBR>1</…>
        <ObservationGroup.FillerOrderID>…</…>
        <ObservationGroup.DataGroupID>0</…>         <!-- OBR-4.1. PRESENT → becomes <HemodataCondition name=DataGroupDescription> -->
        <ObservationGroup.DataGroupDescription>Baseline</…>   <!-- OBR-4.2 -->
        …
      </ObservationGroup>
      <Observation>                                 <!-- OBX, repeating -->
        <Observation.SetIDOBX/> <Observation.ValueType/>
        <Observation.IdentifierCode>HemoMeas_Pressure</…>      <!-- OBX-3.1 → element name Observation.<code> -->
        <Observation.IdentifierDescription/>                    <!-- OBX-3.2 → CustomFieldsValue -->
        <Observation.ValueField1>AO</…> … <Observation.ValueField16/>   <!-- OBX-5 components -->
        <Observation.DateTimeoftheObservation>…</…>                    <!-- OBX-14 → DateTime -->
      </Observation>
    </ORUR01.ObservetionGroup>
  </ORUR01>
</Chameleon_Import>
```

`PostProcessResult` then builds the following:

- `PatientData` is copied as is.
- Each OBR group becomes `ObservationGroup.<Description>`, with the name XML-encoded (e.g.
  `ObservationGroup.Case_x0020_Demographics`). If `DataGroupID` exists, it becomes `HemodataCondition name="<Description>"` instead.
- Each OBX becomes `Observation.<IdentifierCode>/Observation.Details/Observation.ValueFieldN` (only non-empty, trimmed
  values), plus `DateTime` and `CustomFieldsValue`.

**The critical behaviour to match:** Chameleon **omits empty fields**. Data OBRs have `OBR-4 = ^Patient Demographics^-1`
(an empty `.1`, so there's no `DataGroupID` and the group becomes an `ObservationGroup`). Condition OBRs have
`OBR-4 = 0^Baseline^0` (so `DataGroupID` exists and the group becomes a `HemodataCondition`). If the shim emitted empty
`<DataGroupID/>` elements, every group would become a `HemodataCondition`.

### Field order (from the VMD, HL7 2.3)

- **PID:** `PID_SetID`(1), `PatientExternalID1..3`(2.1–2.3), `PatientInternalID1..3`(3.1–3.3), `AlternatePatientID`(4),
  `PatientFamilyName/GivenName/MiddleName`(5.1–5.3), `MothersMaiden…`(6), `DateTimeofBirth`(7), `Sex`(8), `PatientAlias…`(9),
  `Race`(10), `PatientAddress Street/SecondLine/City/StateorProvince/ZipOrPostalCode/Country`(11.1–11.6), `CountyCode`(12),
  `PhoneHomeNumber`(13), `PhoneBusinessNumber`(14), `PrimaryLanguageID/Text`(15), `MaritalStatus`(16), `Religion`(17),
  `PatientAccountNumberID`(18), `PatientSSNNumber`(19), `DriversLicence…`(20.1–20.3), `EthnicGroup`(22), `BirthPlace`(23),
  `Citizenship`(26), `NationaltyID/Text`(28), `PatientDeathDateAndTime`(29).
- **OBR:** `IndexOfOBR`(1), `FillerOrderID`(3), `DataGroupID`(4.1), `DataGroupDescription`(4.2), `DateTime`(7), `EndDateTime`(8), …
- **OBX:** `SetIDOBX`(1), `ValueType`(2), `IdentifierCode`(3.1), `IdentifierDescription`(3.2), `SubID`(4), `ValueField1..16`(5.1–5.16),
  `UnitsIdentifier`(6), `ReferencesRange`(7), `AbnormalFlags`(8), `Probability`(9), `NatureofAbnormalTest`(10), `ObservResultStatus`(11),
  `DateLastObsNormalValues`(12), `UserDefinedAccessChecks`(13), `DateTimeoftheObservation`(14), …
- MSH, PV1 and ORC aren't read by `PostProcessResult`, so they're skipped.

## Known limits

- **No real Chameleon to compare against.** The shim was checked against what `PostProcessResult` reads and against
  successful end-to-end imports. Placement of fields that Interface Server never reads (some PID components) is inferred.
- **Only the MacLab dialect is implemented.** Other Hemolink devices (e.g. Witt) use their own `.vmd` and aren't covered.
- Other assemblies in the application folder may also reference `CHM_CSHARP`. Without `CHM_LIB3` they were broken
  anyway, but check before you rely on them.
