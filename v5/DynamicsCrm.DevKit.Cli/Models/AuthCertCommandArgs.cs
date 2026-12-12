using Spectre.Console.Cli;
using System.ComponentModel;

namespace DynamicsCrm.DevKit.Cli.Models
{
    public sealed class AuthCertCommandArgs : CommandSettings
    {
        [CommandOption("-n|--name <NAME>")]
        [Description("Certificate Common Name (CN) and output file base name (default: DevKit-SPN)")]
        [DefaultValue("DevKit-SPN")]
        public string Name { get; set; } = "DevKit-SPN";

        [CommandOption("-o|--out <DIR>")]
        [Description("Output directory for .cer and .pfx files (default: current directory)")]
        [DefaultValue(".")]
        public string OutputDirectory { get; set; } = ".";

        [CommandOption("-y|--years <YEARS>")]
        [Description("Certificate validity period in years (1-10, default: 1)")]
        [DefaultValue(1)]
        public int Years { get; set; } = 1;

        [CommandOption("--key-size <BITS>")]
        [Description("RSA key size in bits: 2048 or 4096 (default: 2048)")]
        [DefaultValue(2048)]
        public int KeySize { get; set; } = 2048;

        [CommandOption("-p|--password <PASSWORD>")]
        [Description("Optional password to protect the exported .pfx file")]
        public string Password { get; set; } = string.Empty;

        [CommandOption("--install")]
        [Description("Install the generated certificate into CurrentUser\\My store so --certthumbprint works immediately")]
        [DefaultValue(false)]
        public bool Install { get; set; }

        [CommandOption("--force")]
        [Description("Overwrite existing .cer/.pfx files in the output directory")]
        [DefaultValue(false)]
        public bool Force { get; set; }
    }
}
