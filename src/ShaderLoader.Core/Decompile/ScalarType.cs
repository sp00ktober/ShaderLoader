namespace ShaderLoader.Decompile;

// The type of one component: registers hold bits and every instruction reads them as its own type.
internal enum ScalarType { Float, Int, UInt }

// The values of one operand read: as loaded, after its absolute-value modifier, after its negation.
internal enum ReadStep { Loaded, AfterAbs, AfterNegation }
